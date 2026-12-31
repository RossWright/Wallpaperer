using System.Threading.Channels;

namespace Wallpaperer.Watcher;

/// <summary>Waits for a burst of monitor changes to settle, then switches the wallpaper once.</summary>
public sealed class LayoutWatcher(
    IWatchedMonitors monitors,
    Func<IReadOnlyList<WatchedMonitor>, CancellationToken, Task> apply,
    TimeSpan settle,
    TimeSpan? poll = null)
{
    private readonly Channel<TaskCompletionSource?> _signals = Channel.CreateUnbounded<TaskCompletionSource?>();
    private string _handled = "";
    private int _failures;

    public void Notify() => _signals.Writer.TryWrite(null);

    /// <summary>Checks the layout right away and completes when the wallpaper is settled.</summary>
    public Task SyncAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _signals.Writer.TryWrite(done);
        return done.Task;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        Notify();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var waiting = new List<TaskCompletionSource>();
                using (var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    if (poll is { } interval)
                        idle.CancelAfter(interval);
                    try
                    {
                        if (await _signals.Reader.ReadAsync(idle.Token) is { } first)
                            waiting.Add(first);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        await CheckAsync(cancellationToken);
                        continue;
                    }
                }

                try
                {
                    while (waiting.Count == 0)
                    {
                        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        quiet.CancelAfter(settle);
                        try
                        {
                            if (await _signals.Reader.ReadAsync(quiet.Token) is { } next)
                                waiting.Add(next);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            break;
                        }
                    }

                    while (_signals.Reader.TryRead(out var extra))
                        if (extra is not null)
                            waiting.Add(extra);

                    await CheckAsync(cancellationToken);
                }
                finally
                {
                    foreach (var done in waiting)
                        done.TrySetResult();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var present = await monitors.ReadAsync(cancellationToken);
            var fingerprint = LayoutMatching.Fingerprint(present);
            if (fingerprint.Length == 0)
            {
                if (_handled.Length == 0)
                    Retry();
                return;
            }

            if (fingerprint != _handled)
                await apply(present, cancellationToken);
            _handled = fingerprint;
            _failures = 0;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Console.Error.WriteLine("Wallpaperer watcher: " + exception.Message);
            Retry();
        }
    }

    // Try again shortly, for example while the desktop is still starting.
    private void Retry()
    {
        if (++_failures > 5)
            return;
        _ = Task.Delay(TimeSpan.FromSeconds(10))
            .ContinueWith(_ => Notify(), TaskScheduler.Default);
    }
}
