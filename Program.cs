namespace TrafficLight;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--self-check"]) return SelfCheck.Run();
        if (args is ["--animate-zoom", var request])
        {
            ApplicationConfiguration.Initialize();
            return ZoomTransition.Run(request);
        }
        if (args is ["--apply-update", var exe, var oldPid, var staging, var sha] && int.TryParse(oldPid, out int parent))
            return PreviewUpdater.Apply(exe, parent, staging, sha);

        string? completedUpdate = null;
        int helperPid = 0;
        if (args is ["--finish-update", var completedStage, var worker] && int.TryParse(worker, out helperPid))
        {
            completedUpdate = completedStage;
            args = [];
        }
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
        var app = new TrayApp(testProcess, openSettings);
        if (completedUpdate != null) _ = Task.Run(() => PreviewUpdater.CleanupAfterRestart(completedUpdate, helperPid));
        Application.Run(app);
        return 0;
    }
}
