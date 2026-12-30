using System.Runtime.InteropServices;
using RossWright.MetalInjection;

namespace Wallpaperer.Services;

/// <summary>
/// Minimizes all windows to show the desktop, then brings them back on the
/// next key or click. Windows does not restore them when the desktop is clicked.
/// </summary>
[Singleton<IDesktopPreview>]
public sealed class WindowsDesktopPreview : IDesktopPreview
{
    public async Task ShowUntilDismissedAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Desktop preview on Windows only runs on Windows.");

        var own = GetForegroundWindow();
        GetWindowThreadProcessId(own, out var owner);
        if (owner != Environment.ProcessId)
            own = 0;

        // MinimizeAll and UndoMinimizeALL have one direction each. A second
        // ToggleDesktop from the same process can leave the windows hidden.
        Shell(shell => shell.MinimizeAll());
        try
        {
            await Task.Delay(300, cancellationToken);
            await WaitForInputAsync(cancellationToken);
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                Shell(shell => shell.UndoMinimizeALL());
                if (own != 0)
                    await BringBackAsync(own);
            }
        }
    }

    public Task RestoreAsync() => Task.CompletedTask;

    // The shell restores windows asynchronously.
    private static async Task BringBackAsync(nint window)
    {
        for (var i = 0; i < 10 && IsIconic(window); i++)
            await Task.Delay(100);
        if (IsIconic(window))
            ShowWindow(window, 9 /* SW_RESTORE */);
        SetForegroundWindow(window);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Shell(Action<dynamic> command)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application", throwOnError: true)
                ?? throw new DesktopPreviewException("Could not preview the desktop.");
            object shell = Activator.CreateInstance(shellType)!;
            try
            {
                command(shell);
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
            if (code >= 0 && Dismisses((int)wParam))
                _done.TrySetResult();
            return CallNextHookEx(0, code, wParam, lParam);
        }
    }

    /// <summary>A key press, a mouse button press, or the wheel. Moving the mouse does not count.</summary>
    internal static bool Dismisses(int message) => message is
        0x0100 or 0x0104 // WM_KEYDOWN, WM_SYSKEYDOWN
        or 0x0201 or 0x0204 or 0x0207 or 0x020B // left, right, middle, extra button down
        or 0x020A or 0x020E; // wheel

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int process);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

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
