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
            CheckButtonColors();
            Require(Preferences.ProcessNames(" Chrome.EXE; ChatGPT\r\nchrome ").SetEquals(["chrome", "chatgpt"]));
            Require(Texts.Get("Settings", Texts.CultureFor("ko")) == "설정");
            Require(Texts.Get("Settings", Texts.CultureFor("en")) == "Settings");
            Require(Texts.Product == "Windows TrafficLight" && Texts.Get("About", Texts.CultureFor("ko")) == "정보");
            Require(Version.TryParse(Texts.Version, out var displayedVersion) && displayedVersion.Revision == -1);
            CheckSettings();
            CheckCaptionMovement();
            Require(WindowTracker.HoldCaptionColor(4000, 4000));
            Require(WindowTracker.HoldCaptionColor(4000, 4499));
            Require(!WindowTracker.HoldCaptionColor(4000, 4500));
            CheckExplorerCaption();
            CheckSpecialCaptions();
            CheckDragPlacement();
            CheckZoomTransition();
            CheckUpdater();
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

    private static void CheckButtonColors()
    {
        var state = new OverlayState(true, new Native.RECT(0, 0, 148, 32), Color.FromArgb(28, 28, 28),
            true, false, true, true, false, 0, 1, false);
        var layout = TrafficLightRenderer.Layout(state);
        int[] expected = [0xFEBC2E, 0x28C840, 0xFF5F57];

        foreach (bool active in new[] { true, false })
        foreach (bool hover in new[] { true, false })
        foreach (int pressed in new[] { -1, 0, 1, 2 })
        {
            using var bitmap = TrafficLightRenderer.Render(state with { Active = active }, layout, pressed, hover);
            for (int i = 0; i < layout.Length; i++)
            {
                var center = layout[i].Center;
                int solid = 0;
                for (int y = (int)center.Y - 4; y <= (int)center.Y + 4; y++)
                for (int x = (int)center.X - 4; x <= (int)center.X + 4; x++)
                    if ((bitmap.GetPixel(x, y).ToArgb() & 0xFFFFFF) == expected[i]) solid++;
                Require(solid > 40);
            }
        }

        var disabled = state with { CanMaximize = false };
        using var disabledBitmap = TrafficLightRenderer.Render(disabled, TrafficLightRenderer.Layout(disabled), -1, false);
        var zoom = layout[1].Center;
        var disabledColor = disabledBitmap.GetPixel((int)zoom.X, (int)zoom.Y);
        Require(disabledColor.R == disabledColor.G && disabledColor.G == disabledColor.B);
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

    private static void CheckDragPlacement()
    {
        var cover = new Native.RECT(940, 104, 1098, 140);
        var frame = new Native.RECT(100, 100, 1100, 800);
        var moved = Overlay.MovePlacement(cover, frame, new Native.RECT(300, 150, 1300, 850));
        Require(moved is { Left: 1140, Top: 154, Right: 1298, Bottom: 190 });
        Require(Overlay.MovePlacement(cover, frame, new Native.RECT(300, 150, 1301, 850)).Equals(cover));
    }

    private static void CheckZoomTransition()
    {
        var normal = new Rectangle(200, 150, 800, 500);
        var expanded = new Rectangle(0, 24, 2400, 1300);
        Require(ZoomTransition.Interpolate(normal, expanded, 0) == normal);
        Require(ZoomTransition.Interpolate(normal, expanded, 0.5) == new Rectangle(100, 87, 1600, 900));
        Require(ZoomTransition.Interpolate(normal, expanded, 1) == expanded);
        Require(ZoomTransition.Interpolate(expanded, normal, 0.5) == ZoomTransition.Interpolate(normal, expanded, 0.5));
    }

    private static void CheckExplorerCaption()
    {
        // Maximized Explorer on a monitor with a top work-area inset.
        var visible = new Native.RECT(0, 24, 2560, 1440);
        var title = new Native.TITLEBARINFOEX
        {
            Minimize = new(2419, 24, 2466, 53),
            Maximize = new(2466, 24, 2512, 53),
            Close = new(2512, 24, 2560, 53),
        };
        Require(System.Runtime.InteropServices.Marshal.SizeOf<Native.TITLEBARINFOEX>() == 140);
        var cover = WindowTracker.ExplorerCaptionBounds(title, visible, 1, out bool min, out bool max);
        Require(min && max && cover is { Left: 2419, Top: 24, Right: 2560, Bottom: 53 });
        title.CloseState = Native.STATE_SYSTEM_OFFSCREEN;
        Require(WindowTracker.ExplorerCaptionBounds(title, visible, 1, out _, out _).IsEmpty);
        title.CloseState = 0;
        title.Minimize.Left = 2000;
        Require(WindowTracker.ExplorerCaptionBounds(title, visible, 1, out _, out _).IsEmpty);
    }

    private static void CheckSpecialCaptions()
    {
        const long topmost = Native.WS_EX_TOPMOST;
        Require(WindowTracker.IsFloatingChromiumPlayer("Chrome_WidgetWin_1", Native.WS_CAPTION, topmost));
        Require(!WindowTracker.IsFloatingChromiumPlayer("Chrome_WidgetWin_1", Native.WS_CAPTION, 0));
        Require(!WindowTracker.IsFloatingChromiumPlayer("Chrome_WidgetWin_1", Native.WS_MAXIMIZEBOX, topmost));
        Require(!WindowTracker.IsFloatingChromiumPlayer("EVA_Window_Dblclk", Native.WS_CAPTION, topmost));
        long buttons = Native.WS_SYSMENU | Native.WS_MINIMIZEBOX | Native.WS_MAXIMIZEBOX;
        Require(WindowTracker.IsKakaoCaption("EVA_Window_Dblclk", buttons));
        Require(!WindowTracker.IsKakaoCaption("EVA_Window_Dblclk", Native.WS_POPUP));

        var visible = new Native.RECT(4329, 413, 4819, 1251);
        var title = new Native.TITLEBARINFOEX
        {
            Minimize = new(4745, 419, 4769, 443),
            Maximize = new(4767, 419, 4791, 443),
            Close = new(4789, 419, 4813, 443),
        };
        var cover = WindowTracker.KakaoCaptionBounds(title, visible, 1);
        Require(cover is { Left: 4731, Top: 419, Right: 4815, Bottom: 443 });
        title.Maximize.Left -= 8;
        Require(WindowTracker.KakaoCaptionBounds(title, visible, 1).IsEmpty);
        var empty = new Native.TITLEBARINFOEX();
        Require(WindowTracker.IsUnreportedKakaoChat(empty, 0, 0, Native.WS_EX_ACCEPTFILES, IntPtr.Zero));
        Require(!WindowTracker.IsUnreportedKakaoChat(empty, 0, 2, Native.WS_EX_ACCEPTFILES, IntPtr.Zero));
        Require(!WindowTracker.IsUnreportedKakaoChat(empty, 0, 0, 0, IntPtr.Zero));
        Require(!WindowTracker.IsUnreportedKakaoChat(empty, 0, 0, Native.WS_EX_ACCEPTFILES, new IntPtr(1)));
        Require(!WindowTracker.IsUnreportedKakaoChat(title, 0, 0, Native.WS_EX_ACCEPTFILES, IntPtr.Zero));
        empty.CloseState = Native.STATE_SYSTEM_INVISIBLE;
        Require(!WindowTracker.IsUnreportedKakaoChat(empty, 0, 0, Native.WS_EX_ACCEPTFILES, IntPtr.Zero));
        var chat = new Native.RECT(3109, 460, 3584, 1100);
        Require(WindowTracker.KakaoButtonGroup(chat, 1, 3566, 466, 490) is
            { Left: 3496, Top: 466, Right: 3580, Bottom: 490 });
    }

    private static void CheckUpdater()
    {
        const string sha = "895221360edfed5e890210283e6a48b80ebe0a90f37e56fe2481063cde499106";
        const string release = """
            {"tag_name":"v1.0.4","draft":false,"prerelease":false,"assets":[
              {"name":"TrafficLight.Preview.exe","state":"uploaded","size":52000000,
              "browser_download_url":"https://github.com/kbm323/Windows-TrafficLight/releases/download/v1.0.4/TrafficLight.Preview.exe",
              "digest":"sha256:895221360edfed5e890210283e6a48b80ebe0a90f37e56fe2481063cde499106"}]}
            """;
        var available = PreviewUpdater.ReadRelease(release, new Version(1, 0, 3));
        Require(available?.Version == new Version(1, 0, 4) && available.Sha256 == sha);
        Require(available?.Download.AbsolutePath.EndsWith("/TrafficLight.Preview.exe", StringComparison.Ordinal) == true);
        var renamed = PreviewUpdater.ReadRelease(release.Replace("TrafficLight.Preview.exe", "WindowsTrafficLight.exe"), new Version(1, 0, 3));
        Require(renamed?.Download.AbsolutePath.EndsWith("/WindowsTrafficLight.exe", StringComparison.Ordinal) == true);
        Require(PreviewUpdater.ReadRelease(release, new Version(1, 0, 4)) == null);
        Require(PreviewUpdater.ReadRelease(release, new Version(1, 0, 5)) == null);
        Require(PreviewUpdater.HashMatches(Convert.FromHexString(sha), sha.ToUpperInvariant()));
        Require(!PreviewUpdater.HashMatches(new byte[32], sha));
        Require(RejectsRelease(release.Replace("github.com", "example.org")));
        Require(RejectsRelease(release.Replace("sha256:", "sha1:")));
        Require(RejectsRelease(release.Replace("52000000", "999999999")));
        Require(RejectsRelease(release.Replace("\"prerelease\":false", "\"prerelease\":true")));

        var temp = Directory.CreateTempSubdirectory("trafficlight-update-check-");
        string target = Path.Combine(temp.FullName, "preview.exe");
        string candidate = Path.Combine(temp.FullName, "candidate.exe");
        string backup = Path.Combine(temp.FullName, "previous.exe");
        try
        {
            File.WriteAllText(target, "old preview");
            File.WriteAllText(candidate, "new preview");
            int starts = 0;
            try
            {
                PreviewUpdater.InstallAndRestart(target, temp.FullName, _ =>
                {
                    if (++starts == 1) throw new IOException("Test restart failure.");
                });
                Require(false);
            }
            catch (IOException)
            {
                Require(starts == 2 && File.ReadAllText(target) == "old preview" && !File.Exists(backup));
            }
            File.WriteAllText(candidate, "new preview");
            PreviewUpdater.InstallAndRestart(target, temp.FullName, _ => {});
            Require(File.ReadAllText(target) == "new preview" && File.ReadAllText(backup) == "old preview");
        }
        finally
        {
            File.Delete(target);
            File.Delete(candidate);
            File.Delete(backup);
            temp.Delete();
        }
    }

    private static bool RejectsRelease(string json)
    {
        try
        {
            PreviewUpdater.ReadRelease(json, new Version(1, 0, 3));
            return false;
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }
}
