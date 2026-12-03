namespace TrafficLight;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--self-check"]) return SelfCheck.Run();
        bool openSettings = args.Contains("--settings", StringComparer.Ordinal);
        string[] mode = args.Where(static arg => arg != "--settings").ToArray();
        string? testProcess = mode is ["--test-application", var target] ? target : null;
        if (mode.Length > 0 && testProcess == null) return 2;
        string mutexName = testProcess == null ? @"Local\WindowsTrafficLight.Preview" : @"Local\WindowsTrafficLight.Preview.Test";
        using var mutex = new Mutex(true, mutexName, out bool first);
        if (!first)
        {
            if (testProcess != null) return 3;
            IntPtr control = Native.FindWindow(null, TrayApp.ControlWindowName);
            if (control != IntPtr.Zero) Native.PostMessage(control, TrayApp.WM_APP_ACTIVATE, IntPtr.Zero, IntPtr.Zero);
            return 0;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp(testProcess, openSettings));
        return 0;
    }
}
