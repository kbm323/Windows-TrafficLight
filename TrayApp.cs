using Microsoft.Win32;
using System.Globalization;

namespace TrafficLight;

internal sealed class TrayApp : ApplicationContext
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "WindowsTrafficLight.Preview";
    public const string ControlWindowName = "WindowsTrafficLight.Preview.Control";
    private const string TestControlWindowName = "WindowsTrafficLight.Preview.Test.Control";
    public const int WM_APP_ACTIVATE = Native.WM_APP + 1;
    private readonly WindowTracker tracker;
    private readonly string? testProcess;
    private readonly NotifyIcon tray;
    private readonly Icon trayIcon;
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem enabledItem = new();
    private readonly ToolStripMenuItem startupItem = new();
    private readonly ToolStripMenuItem settingsItem = new();
    private readonly ToolStripMenuItem exitItem = new();
    private readonly ControlWindow control;
    private Preferences preferences;
    private SettingsForm? settings;
    private bool startupEnabled;
    private bool exiting;

    public TrayApp(string? testProcess, bool openSettings)
    {
        this.testProcess = testProcess;
        tracker = new WindowTracker(testProcess);
        bool loaded = Preferences.TryLoad(out preferences);
        if (testProcess != null) preferences = new();
        CultureInfo.CurrentUICulture = Texts.CultureFor(preferences.Language);

        enabledItem.Click += (_, _) => SetEnabled(!enabledItem.Checked);
        startupItem.Click += (_, _) => ChangeStartup(!startupEnabled);
        settingsItem.Click += (_, _) => OpenSettings();
        exitItem.Click += (_, _) => ExitThread();
        menu.Items.AddRange([enabledItem, settingsItem, startupItem, new ToolStripSeparator(), exitItem]);

        trayIcon = TrafficLightRenderer.CreateTrayIcon(SystemInformation.SmallIconSize.Width * 2);
        tray = new NotifyIcon { Icon = trayIcon, ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) SetEnabled(!enabledItem.Checked);
        };

        bool startupRead = testProcess != null || TryReadStartup(out startupEnabled);
        ApplyPreferences();
        control = new ControlWindow(this, testProcess != null);
        if (!loaded && testProcess == null) Notify("LoadError", ToolTipIcon.Warning);
        if (!startupRead) Notify("StartupReadError", ToolTipIcon.Warning);
        if (openSettings) OpenSettings();
    }

    private static string T(string key) => Texts.Get(key);
    private void Notify(string key, ToolTipIcon icon) =>
        tray.ShowBalloonTip(3500, Texts.Product, T(key), icon);

    private void ApplyPreferences()
    {
        CultureInfo.CurrentUICulture = Texts.CultureFor(preferences.Language);
        enabledItem.Text = T("Enabled");
        settingsItem.Text = T("Settings");
        startupItem.Text = T("StartWindows");
        exitItem.Text = T("Exit");
        enabledItem.Checked = preferences.Enabled;
        startupItem.Checked = startupEnabled;
        startupItem.Enabled = testProcess == null;
        tray.Text = $"{Texts.Product} · {T(testProcess != null ? "Test" : preferences.Enabled ? "Active" : "Paused")}";
        if (!preferences.Enabled) tracker.Stop();
        tracker.Configure(preferences);
        if (preferences.Enabled) tracker.Start();
    }

    private void SetEnabled(bool enabled)
    {
        if (!WritePreferences(preferences with { Enabled = enabled })) return;
        ApplyPreferences();
    }

    private bool WritePreferences(Preferences updated)
    {
        try
        {
            if (testProcess == null) updated.Save();
            preferences = updated;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError("SaveError", error);
            return false;
        }
    }

    private void OpenSettings()
    {
        if (settings is { IsDisposed: false })
        {
            settings.Activate();
            return;
        }

        settings = new SettingsForm(preferences, startupEnabled, testProcess != null, (updated, startup) =>
        {
            if (!WritePreferences(updated with { Enabled = preferences.Enabled })) return false;
            ApplyPreferences();
            return startup == startupEnabled || ChangeStartup(startup);
        });
        settings.Show();
    }

    private static bool TryReadStartup(out bool enabled)
    {
        enabled = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            enabled = key?.GetValue(RunValue) is string;
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private bool ChangeStartup(bool enabled)
    {
        if (testProcess != null) return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue(RunValue, false);
            startupEnabled = enabled;
            startupItem.Checked = enabled;
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            ShowError("StartupError", error);
            return false;
        }
    }

    private static void ShowError(string key, Exception error)
    {
        System.Diagnostics.Debug.WriteLine(error);
        MessageBox.Show(T(key), Texts.Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    protected override void ExitThreadCore()
    {
        if (exiting) return;
        exiting = true;
        settings?.Dispose();
        tracker.Dispose();
        tray.Visible = false;
        tray.Dispose();
        menu.Dispose();
        trayIcon.Dispose();
        control.DestroyHandle();
        base.ExitThreadCore();
    }

    private sealed class ControlWindow : NativeWindow
    {
        private const int WM_CLOSE = 0x0010;
        private readonly TrayApp app;

        public ControlWindow(TrayApp app, bool testing)
        {
            this.app = app;
            CreateHandle(new CreateParams { Caption = testing ? TestControlWindowName : ControlWindowName });
        }

        protected override void WndProc(ref Message message)
        {
            switch (message.Msg)
            {
                case WM_APP_ACTIVATE:
                    app.Notify("AlreadyRunning", ToolTipIcon.Info);
                    app.OpenSettings();
                    return;
                case WM_CLOSE:
                    app.ExitThread();
                    return;
            }
            base.WndProc(ref message);
        }
    }
}
