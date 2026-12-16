using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AuroraShell;

internal static class Program
{
    private static Mutex? _single;

    [STAThread]
    private static void Main()
    {
        if (!EnsureSingleInstance())
            return;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new ShellForm());
        GC.KeepAlive(_single);
    }

    private static bool EnsureSingleInstance()
    {
        _single = new Mutex(true, @"Local\OneHistory.AuroraShell", out var first);
        if (first)
            return true;

        var self = Environment.ProcessId;
        var name = Process.GetCurrentProcess().ProcessName;
        foreach (var peer in Process.GetProcessesByName(name))
        {
            using (peer)
            {
                if (peer.Id == self || peer.MainWindowHandle == IntPtr.Zero)
                    continue;
                if (IsIconic(peer.MainWindowHandle))
                    ShowWindow(peer.MainWindowHandle, 9);
                SetForegroundWindow(peer.MainWindowHandle);
                break;
            }
        }
        return false;
    }

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
}
