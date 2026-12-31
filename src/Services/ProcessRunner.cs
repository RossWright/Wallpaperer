using System.Diagnostics;
using System.Runtime.InteropServices;

using RossWright.MetalInjection;

namespace Wallpaperer.Services;

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

[Singleton<IProcessRunner>]
public sealed class SystemProcessRunner : IProcessRunner
{
    private readonly TimeSpan? _timeout;

    public SystemProcessRunner()
    {
    }

    /// <summary>Stops a helper that does not exit, so a login watcher cannot wait forever.</summary>
    public SystemProcessRunner(TimeSpan timeout) => _timeout = timeout;

    public async Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        if (!process.Start())
            throw new InvalidOperationException($"Could not start {fileName}.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = _timeout is { } limit ? new CancellationTokenSource(limit) : null;
        using var linked = timeout is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var waitToken = linked?.Token ?? cancellationToken;
        using var killOnCancel = waitToken.Register(() => TryTerminate(process));
        try
        {
            await process.WaitForExitAsync(waitToken);
        }
        catch (OperationCanceledException)
        {
            TryTerminate(process);
            if (!process.WaitForExit(TimeSpan.FromSeconds(2)))
                TryKill(process);

            // A helper timeout is a failed read, not a watcher shutdown.
            if (!cancellationToken.IsCancellationRequested)
                return new ProcessResult(124, await stdoutTask, "Timed out.");

            throw;
        }

        return new ProcessResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static void TryTerminate(Process process)
    {
        try
        {
            if (!process.HasExited)
                kill(process.Id, SigTerm);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private const int SigTerm = 15;

    [DllImport("libc", SetLastError = true, EntryPoint = "kill")]
    private static extern int kill(int pid, int sig);
}
