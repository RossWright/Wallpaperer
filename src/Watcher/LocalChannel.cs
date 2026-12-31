using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Wallpaperer.Watcher;

/// <summary>A one-line request and reply channel between Wallpaperer processes of the same user.</summary>
public sealed class LocalChannel : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly FileStream _lock;

    private LocalChannel(FileStream held) => _lock = held;

    private static string PipeName(string directory, string role)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(directory))))[..12];
        return $"wallpaperer-{role}-{hash}";
    }

    /// <summary>Claims the role, or returns null when another process holds it.</summary>
    public static LocalChannel? TryHost(string directory, string role, Func<string, Task<string>> handle)
    {
        Directory.CreateDirectory(directory);
        FileStream held;
        try
        {
            held = new FileStream(Path.Combine(directory, role + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }

        var channel = new LocalChannel(held);
        var name = PipeName(directory, role);
        _ = Task.Run(() => channel.ServeAsync(name, handle));
        return channel;
    }

    private async Task ServeAsync(string name, Func<string, Task<string>> handle)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var request = await reader.ReadLineAsync(_stop.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), _stop.Token);
                if (request is null)
                    continue;
                string reply;
                try
                {
                    reply = await handle(request);
                }
                catch (Exception exception)
                {
                    reply = "error " + exception.Message.ReplaceLineEndings(" ");
                }

                await writer.WriteLineAsync(reply);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException)
            {
                await Task.Delay(200);
            }
        }
    }

    public static bool IsHosted(string directory, string role)
    {
        var path = Path.Combine(directory, role + ".lock");
        if (!File.Exists(path))
            return false;
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task<string?> SendAsync(string directory, string role, string request, TimeSpan timeout)
    {
        if (!IsHosted(directory, role))
            return null;
        using var limit = new CancellationTokenSource(timeout);
        try
        {
            await using var pipe = new NamedPipeClientStream(".", PipeName(directory, role), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(limit.Token);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(request);
            return await reader.ReadLineAsync(limit.Token);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or TimeoutException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _lock.Dispose();
    }
}
