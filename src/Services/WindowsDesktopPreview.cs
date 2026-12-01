using System.Runtime.InteropServices;
using RossWright.MetalInjection;

namespace Wallpaperer.Services;

/// <summary>
/// Shows the desktop the way Win+D does, then brings the windows back on the
/// next key or click. Windows does not restore them when the desktop is clicked.
/// </summary>
[Singleton<IDesktopPreview>]
public sealed class WindowsDesktopPreview : IDesktopPreview
{
    public async Task ShowUntilDismissedAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Desktop preview on Windows only runs on Windows.");

        ToggleDesktop();
        try
        {
            await Task.Delay(300, cancellationToken);
            await WaitForInputAsync(cancellationToken);
        }
        finally
        {
            ToggleDesktop();
        }
    }

    public Task RestoreAsync() => Task.CompletedTask;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ToggleDesktop()
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application", throwOnError: true)
                ?? throw new DesktopPreviewException("Could not preview the desktop.");
            dynamic shell = Activator.CreateInstance(shellType)!;
            try
            {
                shell.ToggleDesktop();
            }
            finally
            {
                Marshal.ReleaseComObject(shell);
            }
        }
        catch (DesktopPreviewException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new DesktopPreviewException("Could not preview the desktop. " + exception.Message);
        }
    }

    private static Task WaitForInputAsync(CancellationToken cancellationToken)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hook = new InputHook(done);
        var registration = cancellationToken.Register(() => done.TrySetCanceled(cancellationToken));
        return done.Task.ContinueWith(
            task =>
            {
                registration.Dispose();
                hook.Dispose();
                return task;
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap();
    }

    private sealed class InputHook : IDisposable
    {
        private readonly TaskCompletionSource _done;
        private readonly HookProc _proc;
        private readonly nint _keyboard;
        private readonly nint _mouse;

        public InputHook(TaskCompletionSource done)
        {
            _done = done;
            _proc = OnEvent;
            var module = GetModuleHandle(null);
            _keyboard = SetWindowsHookEx(13, _proc, module, 0);
            _mouse = SetWindowsHookEx(14, _proc, module, 0);
            if (_keyboard == 0 || _mouse == 0)
            {
                Dispose();
                throw new DesktopPreviewException("Could not preview the desktop. Waiting for a key or click failed.");
            }
        }

        public void Dispose()
        {
            if (_keyboard != 0)
                UnhookWindowsHookEx(_keyboard);
            if (_mouse != 0)
                UnhookWindowsHookEx(_mouse);
        }

        private nint OnEvent(int code, nint wParam, nint lParam)
        {
            if (code >= 0)
                _done.TrySetResult();
            return CallNextHookEx(0, code, wParam, lParam);
        }
    }

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, HookProc proc, nint module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? module);
}
