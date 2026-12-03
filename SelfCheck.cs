namespace TrafficLight;

internal static class SelfCheck
{
    public static int Run()
    {
        try
        {
            var state = new OverlayState(true, new Native.RECT(0, 0, 224, 66), Color.White,
                true, false, true, true, false, 0, 1.5f, false, CaptionDesign.Default);
            var buttons = TrafficLightRenderer.Layout(state);
            Require(buttons[0].Kind == ButtonKind.Minimize && buttons[1].Kind == ButtonKind.Zoom &&
                buttons[2].Kind == ButtonKind.Close);
            Require(buttons[0].Radius * 2 == 21 && buttons[1].Center.X - buttons[0].Center.X == 40.5f);
            Require(TrafficLightRenderer.Layout(state with { Design = CaptionDesign.Original })[0].Kind == ButtonKind.Close);
            Require(TrafficLightRenderer.Layout(state with { CloseOnly = true }).Length == 1);
            var narrow = state with
            {
                Bounds = new Native.RECT(0, 0, 40, 20),
                Design = new CaptionDesign(24, 32, 28, -16),
            };
            var layout = TrafficLightRenderer.Layout(narrow);
            Require(layout[0].Center.X - layout[0].Radius >= 0 && layout[^1].Center.X + layout[^1].Radius <= 40);
            Require(layout.All(button => button.Center.Y - button.Radius >= 0 && button.Center.Y + button.Radius <= 20));
            Require(Preferences.ProcessNames(" Chrome.EXE; ChatGPT\r\nchrome ").SetEquals(["chrome", "chatgpt"]));
            Require(Texts.Get("Settings", Texts.CultureFor("ko")) == "설정");
            Require(Texts.Get("Settings", Texts.CultureFor("en")) == "Settings");
            CheckSettings();
            CheckCaptionMovement();
            CheckClientOverlay();
            return 0;
        }
        catch (InvalidOperationException)
        {
            return 1;
        }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("TrafficLight check failed.");
    }

    private static void CheckSettings()
    {
        var temp = Directory.CreateTempSubdirectory("trafficlight-preview-");
        string file = Path.Combine(temp.FullName, "settings.json");
        try
        {
            Require(Preferences.TryLoad(file, out var defaults) && defaults.Design == CaptionDesign.Default);
            new Preferences { Design = CaptionDesign.Wide, Allow = "chrome.exe", Exclude = "chatgpt.exe",
                AllowOnly = true, Language = "ko", Enabled = false }.Save(file);
            Require(Preferences.TryLoad(file, out var saved));
            Require(saved.Design == CaptionDesign.Wide && saved.Language == "ko" && !saved.Enabled && saved.AllowOnly);
            Require(saved.Allow == "chrome" && saved.Exclude == "chatgpt");
            File.WriteAllText(file, "{");
            Require(!Preferences.TryLoad(file, out var fallback) && fallback.Design == CaptionDesign.Default);
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".tmp");
            temp.Delete();
        }
    }

    private static void CheckCaptionMovement()
    {
        var frame = new Native.RECT(100, 100, 1100, 900);
        var moved = new Native.RECT(140, 500, 1140, 1300);
        var clippedBelow = new Native.RECT(140, 500, 1140, 1000);
        var key = WindowTracker.ProbeKey.FromFrame(10, 96, false, true, frame, frame, false);
        Require(key == WindowTracker.ProbeKey.FromFrame(10, 96, false, true, moved, clippedBelow, false));
        Require(key != WindowTracker.ProbeKey.FromFrame(10, 144, false, true, moved, clippedBelow, false));
        Require(key != WindowTracker.ProbeKey.FromFrame(10, 96, true, true, moved, clippedBelow, false));
        clippedBelow.Top += 20;
        Require(key != WindowTracker.ProbeKey.FromFrame(10, 96, false, true, moved, clippedBelow, false));
    }

    private static void CheckClientOverlay()
    {
        var client = new Native.RECT(0, 0, 1000, 700);
        var attached = WindowTracker.ToClientBounds(
            new Native.RECT(940, 104, 1098, 140), client, new Native.POINT(100, 100));
        var translated = WindowTracker.ToClientBounds(
            new Native.RECT(1140, 154, 1298, 190), client, new Native.POINT(300, 150));
        Require(attached is { Left: 840, Top: 4, Right: 998, Bottom: 40 } && attached.Equals(translated));
        Require(WindowTracker.ToClientBounds(
            new Native.RECT(940, 98, 1098, 140), client, new Native.POINT(100, 100)) == null);
    }
}
