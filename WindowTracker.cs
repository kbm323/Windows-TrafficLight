using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using static TrafficLight.Native;

namespace TrafficLight;

/// <summary>
/// Watches every top-level window and keeps one <see cref="Overlay"/> on top of the
/// caption buttons of each eligible window. Runs entirely on the UI thread.
/// </summary>
internal sealed class WindowTracker : IDisposable
{
    private const int ImmediatePlacementMs = 120;
    private const int CaptionColorHoldMs = 500;
    private enum CaptionSource { HitTest, Explorer, KakaoTalk }

    private sealed record Geometry(RECT Cover, float Scale, bool Maximized, bool CanMinimize, bool CanMaximize,
        bool CloseOnly, int CornerRadius, bool Topmost, RECT? DragReference);

    /// <summary>Caption button position learned through WM_NCHITTEST, relative to the frame's top-right corner.</summary>
    internal readonly record struct ProbeKey(uint Pid, uint Dpi, bool Maximized, bool Caption,
        int Width, int Height, int ClipTop, int ClipRight, bool CoversMonitor)
    {
        public static ProbeKey FromFrame(uint pid, uint dpi, bool maximized, bool caption,
            RECT frame, RECT visible, bool coversMonitor) =>
            // Clipping the bottom or left edge while dragging does not move the caption within the frame.
            new(pid, dpi, maximized, caption, frame.Width, frame.Height,
                visible.Top - frame.Top, frame.Right - visible.Right, coversMonitor);
    }
    private sealed record Probe(ProbeKey Key, RECT Relative, bool HasMinimize, bool HasMaximize,
        long Time, bool TimedOut = false, int Misses = 0)
    {
        public bool Found => !Relative.IsEmpty;
    }

    private static readonly OverlayState Hidden = new(false, default, Color.Empty, false, false, false, false, false, 0, 1, false);

    private readonly Dictionary<IntPtr, Overlay> overlays = new();
    private readonly Dictionary<(IntPtr Window, bool Maximized), Probe> probes = new();
    private readonly Dictionary<uint, (string Name, bool Elevated)> processes = new();
    private readonly Dictionary<IntPtr, long> transitionStarted = new();
    private readonly HashSet<IntPtr> moving = new();
    private readonly HashSet<IntPtr> resampleSoon = new();
    private readonly HashSet<IntPtr> retryProbeSoon = new();
    private readonly HashSet<IntPtr> locationChanges = new();
    private readonly HashSet<IntPtr> originalOverlays = new();
    private readonly HashSet<uint> originalPids = new();
    private readonly List<IntPtr> hooks = new();
    private readonly WinEventProc eventProc;
    private readonly System.Windows.Forms.Timer heartbeat = new() { Interval = 4000 };
    private readonly System.Windows.Forms.Timer resampleTimer = new() { Interval = 250 };
    private readonly uint ownPid = (uint)Environment.ProcessId;
    private readonly System.Windows.Forms.Timer locationTimer = new() { Interval = 16 };
    private readonly bool isWindows11 = Environment.OSVersion.Version.Build >= 22000;
    private IntPtr foreground;
    private readonly string? testProcess;
    private readonly HashSet<string> knownFrameless = Preferences.ProcessNames("ChatGPT, Codex, CodexBrowser, chrome, msedge");
    private HashSet<string> allowed = Preferences.ProcessNames("");
    private HashSet<string> excluded = Preferences.ProcessNames("");
    private Preferences preferences = new();
    private bool running;

    public WindowTracker(string? testProcess = null)
    {
        this.testProcess = testProcess;
        eventProc = OnWinEvent; // keep the delegate alive while hooks exist
        heartbeat.Tick += (_, _) => Heartbeat();
        resampleTimer.Tick += (_, _) => FlushResamples();
        locationTimer.Tick += (_, _) =>
        {
            locationTimer.Stop();
            var changed = locationChanges.ToArray();
            locationChanges.Clear();
            foreach (var hwnd in changed) SyncWindow(hwnd, resample: false);
        };
    }

    public void Configure(Preferences updated)
    {
        preferences = updated;
        allowed = Preferences.ProcessNames(updated.Allow);
        excluded = Preferences.ProcessNames(updated.Exclude);
        if (running) SyncAll(resampleAll: false);
    }

    public void Start()
    {
        if (running) return;
        running = true;

        (uint, uint)[] ranges =
        {
            (EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND),
            (EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND),
            (EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND),
            (EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE),
            (EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE),
            (EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED),
        };
        foreach (var (min, max) in ranges)
        {
            IntPtr hook = SetWinEventHook(min, max, IntPtr.Zero, eventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            if (hook != IntPtr.Zero) hooks.Add(hook);
        }

        foreground = GetForegroundWindow();
        heartbeat.Start();
        SyncAll(resampleAll: true);
    }

    public void Stop()
    {
        if (!running) return;
        running = false;
        heartbeat.Stop();
        resampleTimer.Stop();
        locationTimer.Stop();
        foreach (var hook in hooks) UnhookWinEvent(hook);
        hooks.Clear();
        foreach (var overlay in overlays.Values) overlay.Dispose();
        overlays.Clear();
        probes.Clear();
        transitionStarted.Clear();
        moving.Clear();
        resampleSoon.Clear();
        retryProbeSoon.Clear();
        locationChanges.Clear();
        originalOverlays.Clear();
        originalPids.Clear();
        processes.Clear();
    }

    public void Dispose()
    {
        Stop();
        heartbeat.Dispose();
        resampleTimer.Dispose();
        locationTimer.Dispose();
    }

    // ---------------------------------------------------------------- events

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!running || hwnd == IntPtr.Zero || idObject != OBJID_WINDOW || idChild != 0) return;

        if (originalPids.Count != 0 && evt is EVENT_OBJECT_SHOW or EVENT_OBJECT_HIDE or EVENT_OBJECT_DESTROY)
        {
            GetWindowThreadProcessId(hwnd, out uint eventPid);
            if (originalPids.Contains(eventPid))
            {
                var target = GetWindow(hwnd, GW_OWNER);
                if (target != IntPtr.Zero)
                {
                    RefreshOriginalOverlays(scanProcesses: false);
                    SyncWindow(target, resample: false);
                }
                return;
            }
        }

        switch (evt)
        {
            case EVENT_SYSTEM_FOREGROUND:
            {
                IntPtr old = foreground;
                foreground = hwnd;
                if (old != hwnd) SyncWindow(old, resample: false);
                SyncWindow(hwnd, resample: false);
                // Title bars repaint with their active/inactive colours a moment later.
                QueueResample(old);
                QueueResample(hwnd, retryProbe: true);
                return;
            }
            case EVENT_OBJECT_DESTROY:
                Forget(hwnd);
                return;
            case EVENT_SYSTEM_MOVESIZESTART:
                if (overlays.ContainsKey(hwnd)) moving.Add(hwnd);
                return;
            case EVENT_SYSTEM_MOVESIZEEND:
                moving.Remove(hwnd);
                ExpireFailedProbe(hwnd);
                SyncWindow(hwnd, resample: true);
                return;
            case EVENT_SYSTEM_MINIMIZEEND:
                if (overlays.ContainsKey(hwnd))
                    BeginTransition(hwnd, Environment.TickCount64);
                break;
            case EVENT_OBJECT_LOCATIONCHANGE:
                if (moving.Contains(hwnd))
                {
                    SyncWindow(hwnd, resample: false);
                }
                else if (overlays.TryGetValue(hwnd, out var overlay))
                {
                    long now = Environment.TickCount64;
                    if (overlay.LastState is { Visible: true } last && last.Maximized != IsZoomed(hwnd))
                        BeginTransition(hwnd, now);
                    if (transitionStarted.TryGetValue(hwnd, out long started) && now - started <= ImmediatePlacementMs)
                        SyncWindow(hwnd, resample: false);

                    // The frame can still be changing when the first location event arrives.
                    locationChanges.Add(hwnd);
                    locationTimer.Start();
                }
                else if (hwnd == foreground || probes.ContainsKey((hwnd, false)) || probes.ContainsKey((hwnd, true)))
                {
                    locationChanges.Add(hwnd);
                    locationTimer.Start();
                }
                return;
        }

        if (!overlays.ContainsKey(hwnd) && GetAncestor(hwnd, GA_ROOT) != hwnd) return;

        SyncWindow(hwnd, resample: false);
        if (evt is EVENT_OBJECT_SHOW or EVENT_SYSTEM_MINIMIZEEND or EVENT_OBJECT_UNCLOAKED)
            QueueResample(hwnd, retryProbe: true);
    }

    private void Heartbeat()
    {
        foreground = GetForegroundWindow();
        SyncAll(resampleAll: false);
    }

    private void BeginTransition(IntPtr hwnd, long now)
    {
        transitionStarted[hwnd] = now;
        QueueResample(hwnd);
    }

    internal static bool HoldCaptionColor(long started, long now) => now - started < CaptionColorHoldMs;

    private void QueueResample(IntPtr hwnd, bool retryProbe = false)
    {
        if (hwnd == IntPtr.Zero) return;
        resampleSoon.Add(hwnd);
        if (retryProbe) retryProbeSoon.Add(hwnd);
        resampleTimer.Start();
    }

    private void FlushResamples()
    {
        resampleTimer.Stop();
        var list = resampleSoon.ToArray();
        resampleSoon.Clear();
        foreach (var hwnd in list)
        {
            if (retryProbeSoon.Remove(hwnd)) ExpireFailedProbe(hwnd);
            SyncWindow(hwnd, resample: true);
        }
    }

    private void ExpireFailedProbe(IntPtr hwnd)
    {
        var slot = (hwnd, IsZoomed(hwnd));
        if (probes.TryGetValue(slot, out var cached) && !cached.Found)
            probes.Remove(slot);
    }

    private void SyncAll(bool resampleAll)
    {
        RefreshOriginalOverlays();
        var seen = new HashSet<IntPtr>();
        var pids = new HashSet<uint>();
        EnumWindows((hwnd, _) =>
        {
            seen.Add(hwnd);
            GetWindowThreadProcessId(hwnd, out uint pid);
            pids.Add(pid);
            if (overlays.ContainsKey(hwnd) || IsWindowVisible(hwnd))
                SyncWindow(hwnd, resampleAll);
            return true;
        }, IntPtr.Zero);

        foreach (var hwnd in overlays.Keys.Where(h => !seen.Contains(h) || !IsWindow(h)).ToList())
            Forget(hwnd);
        foreach (var slot in probes.Keys.Where(key => !seen.Contains(key.Window)).ToList())
            probes.Remove(slot);
        // PIDs get reused, so forget the elevation of processes that no longer own a window.
        foreach (var pid in processes.Keys.Where(p => !pids.Contains(p)).ToList())
            processes.Remove(pid);
    }

    private void Forget(IntPtr hwnd)
    {
        if (overlays.Remove(hwnd, out var overlay)) overlay.Dispose();
        probes.Remove((hwnd, false));
        probes.Remove((hwnd, true));
        transitionStarted.Remove(hwnd);
        moving.Remove(hwnd);
        resampleSoon.Remove(hwnd);
        retryProbeSoon.Remove(hwnd);
        locationChanges.Remove(hwnd);
    }

    // ---------------------------------------------------------------- sync

    private void SyncWindow(IntPtr hwnd, bool resample)
    {
        if (hwnd == IntPtr.Zero) return;

        var geo = Measure(hwnd);
        overlays.TryGetValue(hwnd, out var overlay);
        if (geo == null)
        {
            overlay?.Update(Hidden);
            return;
        }

        if (overlay == null)
        {
            overlay = new Overlay(hwnd, geo.Topmost);
            overlays[hwnd] = overlay;
            resample = true;
        }

        long now = Environment.TickCount64;
        if (overlay.LastState is { Visible: true } last && last.Maximized != geo.Maximized)
            BeginTransition(hwnd, now);

        if ((resample || overlay.Background == null) && !moving.Contains(hwnd))
        {
            // The first composed frames can still show the previous layout or background.
            if (transitionStarted.TryGetValue(hwnd, out long started) && HoldCaptionColor(started, now))
            {
                QueueResample(hwnd);
            }
            else
            {
                transitionStarted.Remove(hwnd);
                var color = SampleTitleBar(hwnd, geo);
                if (color.HasValue) overlay.Background = color;
            }
        }

        overlay.Update(new OverlayState(
            Visible: true,
            Bounds: geo.Cover,
            Background: overlay.Background ?? DefaultTitleBarColor(),
            Active: hwnd == foreground,
            Maximized: geo.Maximized,
            CanMinimize: geo.CanMinimize,
            CanMaximize: geo.CanMaximize,
            CloseOnly: geo.CloseOnly,
            CornerRadius: geo.CornerRadius,
            Scale: geo.Scale,
            Topmost: geo.Topmost,
            Design: preferences.Design,
            DragReference: geo.DragReference));
    }

    private Geometry? Measure(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || originalOverlays.Contains(hwnd)) return null;

        long style = Style(hwnd), ex = ExStyle(hwnd);
        if ((style & WS_CHILD) != 0 || (ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return null;
        if (IsCloaked(hwnd)) return null;

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == ownPid || originalPids.Contains(pid)) return null;
        var (name, elevated) = ProcessInfo(pid);
        if (elevated || excluded.Contains(name) || preferences.AllowOnly && !allowed.Contains(name)) return null;
        if (testProcess != null && !testProcess.Equals(name, StringComparison.OrdinalIgnoreCase)) return null;

        bool kakao = name.Equals("KakaoTalk", StringComparison.OrdinalIgnoreCase);
        bool topmost = (ex & WS_EX_TOPMOST) != 0;
        if (kakao || topmost && (style & WS_MAXIMIZEBOX) == 0)
        {
            var windowClass = new System.Text.StringBuilder(64);
            if (GetClassName(hwnd, windowClass, windowClass.Capacity) == 0) return null;
            string className = windowClass.ToString();
            if (IsFloatingChromiumPlayer(className, style, ex)) return null;
            if (kakao && !IsKakaoCaption(className, style)) return null;
        }

        bool caption = (style & WS_CAPTION) == WS_CAPTION;
        if (!caption && !kakao && !knownFrameless.Contains(name) && !allowed.Contains(name)) return null;

        RECT frame;
        RECT? dragReference = null;
        if (moving.Contains(hwnd) && GetWindowRect(hwnd, out var before))
        {
            frame = FrameBounds(hwnd);
            if (GetWindowRect(hwnd, out var after) && before.Equals(after)) dragReference = before;
        }
        else frame = FrameBounds(hwnd);
        uint dpi = GetDpiForWindow(hwnd);
        if (dpi == 0) dpi = 96;
        float scale = dpi / 96f;
        if (frame.Width < 120 * scale || frame.Height < 40 * scale) return null;

        bool maximized = IsZoomed(hwnd);
        var windowScreen = Screen.FromHandle(hwnd);
        bool coversMonitor = Covers(frame, windowScreen.Bounds);
        if (!maximized && coversMonitor) return null;
        var screen = maximized ? windowScreen : Screen.FromPoint(new Point(frame.Right - 1, frame.Top));
        if (!maximized && frame.Right > screen.Bounds.Right) return null;
        RECT visible = Intersect(frame, maximized && !coversMonitor ? screen.WorkingArea : screen.Bounds);
        if (visible.IsEmpty) return null;

        RECT cover;
        bool hasMin, hasMax;
        var captionSource = kakao ? CaptionSource.KakaoTalk
            : name.Equals("explorer", StringComparison.OrdinalIgnoreCase) && caption && (style & WS_SYSMENU) != 0
                ? CaptionSource.Explorer : CaptionSource.HitTest;
        var probe = GetProbe(hwnd, visible, ProbeKey.FromFrame(pid, dpi, maximized, caption, frame, visible, coversMonitor),
            captionSource);
        if (probe is { Found: true })
        {
            cover = new RECT(visible.Right + probe.Relative.Left, visible.Top + probe.Relative.Top,
                visible.Right + probe.Relative.Right, visible.Top + probe.Relative.Bottom);
            hasMin = probe.HasMinimize;
            hasMax = probe.HasMaximize;
        }
        else
        {
            // Some standard captions are drawn by DWM and have no button hit-test codes.
            if (kakao || !caption || coversMonitor || (style & WS_SYSMENU) == 0 || probe is null or { TimedOut: true }) return null;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CAPTION_BUTTON_BOUNDS, out RECT b, Marshal.SizeOf<RECT>()) != 0) return null;
            if (b.Width < 20 * scale || b.Height < 10 * scale) return null;
            if (!GetWindowRect(hwnd, out RECT wr)) return null;
            cover = new RECT(wr.Left + b.Left, wr.Top + b.Top, wr.Left + b.Right, wr.Top + b.Bottom);
            if (cover.Left < visible.Left || cover.Right > visible.Right + 2 * scale ||
                cover.Right < visible.Right - 38 * scale || cover.Top < visible.Top - 16 * scale ||
                cover.Top > visible.Top + 12 * scale || cover.Width > 240 * scale) return null;
            hasMin = hasMax = (style & (WS_MINIMIZEBOX | WS_MAXIMIZEBOX)) != 0;
        }

        // Stay inside the visible frame and leave the 1px window border alone.
        int border = maximized ? 0 : 1;
        cover = Intersect(cover, visible);
        cover.Top = Math.Max(cover.Top, frame.Top + border);
        cover.Right = Math.Min(cover.Right, frame.Right - border);
        cover.Left = Math.Max(cover.Left, frame.Left);
        if (cover.Width < 20 * scale || cover.Height < 10 * scale || cover.Height > 90 * scale) return null;

        bool hasSysMenu = (style & WS_SYSMENU) != 0;
        bool canMin = hasMin && (!hasSysMenu || (style & WS_MINIMIZEBOX) != 0);
        bool canMax = hasMax && (!hasSysMenu || (style & WS_MAXIMIZEBOX) != 0);
        if (!caption && (!canMin || !canMax)) return null;

        return new Geometry(cover, scale, maximized, canMin, canMax,
            CloseOnly: !hasMin && !hasMax,
            CornerRadius: CornerRadius(hwnd, maximized, scale) ,
            Topmost: topmost,
            DragReference: dragReference);
    }

    internal static bool IsFloatingChromiumPlayer(string className, long style, long ex) =>
        (ex & WS_EX_TOPMOST) != 0 && (style & WS_MAXIMIZEBOX) == 0 &&
        className.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal);

    internal static bool IsKakaoCaption(string className, long style)
    {
        const long captionButtons = WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
        return className == "EVA_Window_Dblclk" && (style & captionButtons) == captionButtons;
    }

    private int CornerRadius(IntPtr hwnd, bool maximized, float scale)
    {
        if (!isWindows11 || maximized) return 0;
        DwmGetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, out int pref, sizeof(int));
        return pref switch
        {
            1 => 0,                              // DWMWCP_DONOTROUND
            3 => (int)Math.Round(4 * scale) - 1, // DWMWCP_ROUNDSMALL
            _ => (int)Math.Round(8 * scale) - 1,
        };
    }

    private static bool Covers(RECT rect, Rectangle area) =>
        rect.Left <= area.Left && rect.Top <= area.Top && rect.Right >= area.Right && rect.Bottom >= area.Bottom;

    private static RECT Intersect(RECT a, Rectangle b) => Intersect(a, new RECT(b.Left, b.Top, b.Right, b.Bottom));

    private static RECT Intersect(RECT a, RECT b) => new(
        Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top), Math.Min(a.Right, b.Right), Math.Min(a.Bottom, b.Bottom));

    private (string Name, bool Elevated) ProcessInfo(uint pid)
    {
        if (processes.TryGetValue(pid, out var info)) return info;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            info = (process.ProcessName, IsProcessElevated(pid));
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return ("", true);
        }
        processes[pid] = info;
        return info;
    }

    private void RefreshOriginalOverlays(bool scanProcesses = true)
    {
        originalOverlays.Clear();
        if (scanProcesses)
        {
            originalPids.Clear();
            // The released 1.0.0 has owned popups but predates the tray control window.
            foreach (var process in Process.GetProcessesByName("TrafficLight"))
            {
                using (process) originalPids.Add((uint)process.Id);
            }
            if (testProcess != null)
            {
                IntPtr preview = FindWindow(null, TrayApp.ControlWindowName);
                if (GetWindowThreadProcessId(preview, out uint previewPid) != 0) originalPids.Add(previewPid);
            }
        }
        if (originalPids.Count == 0) return;
        var title = new System.Text.StringBuilder(32);
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint pid);
            if (originalPids.Contains(pid) && IsWindowVisible(window) &&
                GetWindowText(window, title, title.Capacity) == "TrafficLight".Length && title.ToString() == "TrafficLight")
            {
                var owner = GetWindow(window, GW_OWNER);
                if (owner != IntPtr.Zero) originalOverlays.Add(owner);
            }
            return true;
        }, IntPtr.Zero);
    }

    // ---------------------------------------------------------------- caption button discovery

    private Probe? GetProbe(IntPtr hwnd, RECT frame, ProbeKey key, CaptionSource source)
    {
        var slot = (hwnd, key.Maximized);
        probes.TryGetValue(slot, out var cached);
        long age = cached == null ? long.MaxValue : Environment.TickCount64 - cached.Time;
        bool sameState = cached?.Key == key;
        if (sameState && (cached!.Found || age < RetryDelay(cached.Misses)))
            return cached;
        if (moving.Contains(hwnd) && cached is { Found: false } && age < 150) return null;

        var measured = source == CaptionSource.HitTest ? null : ReadTitleBar(hwnd, frame, key, source);
        var probe = measured ?? (source == CaptionSource.KakaoTalk
            ? new Probe(key, default, false, false, Environment.TickCount64) : RunProbe(hwnd, frame, key));
        if (!probe.Found && sameState) probe = probe with { Misses = cached!.Misses + 1 };
        probes[slot] = probe;
        return probe;
    }

    private static Probe? ReadTitleBar(IntPtr hwnd, RECT visible, ProbeKey key, CaptionSource source)
    {
        var title = new TITLEBARINFOEX { Size = Marshal.SizeOf<TITLEBARINFOEX>() };
        if (SendMessageTimeout(hwnd, WM_GETTITLEBARINFOEX, IntPtr.Zero, ref title,
            SMTO_BLOCK | SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, source == CaptionSource.KakaoTalk ? 35u : 18u, out _) == IntPtr.Zero)
            return null;

        var cover = ExplorerCaptionBounds(title, visible, key.Dpi / 96f, out bool hasMin, out bool hasMax);
        if (source == CaptionSource.KakaoTalk)
        {
            float scale = key.Dpi / 96f;
            if (IsUnreportedKakaoChat(title, key.ClipTop, key.ClipRight, ExStyle(hwnd), GetWindow(hwnd, GW_OWNER)))
            {
                cover = KakaoButtonGroup(visible, scale, visible.Right - (int)Math.Round(18 * scale),
                    visible.Top + (int)Math.Round(6 * scale), visible.Top + (int)Math.Round(30 * scale));
                hasMin = hasMax = true;
            }
            else
                cover = hasMin && hasMax && !cover.IsEmpty ? KakaoCaptionBounds(title, visible, scale) : default;
        }
        if (cover.IsEmpty) return null;
        return new Probe(key, new RECT(cover.Left - visible.Right, cover.Top - visible.Top,
            cover.Right - visible.Right, cover.Bottom - visible.Top), hasMin, hasMax, Environment.TickCount64);
    }

    internal static bool IsUnreportedKakaoChat(TITLEBARINFOEX title, int clipTop, int clipRight, long ex, IntPtr owner) =>
        owner == IntPtr.Zero && (ex & WS_EX_ACCEPTFILES) != 0 && clipTop == 0 && clipRight == 0 &&
        (title.MinimizeState | title.MaximizeState | title.CloseState) == 0 &&
        title.Minimize.IsEmpty && title.Maximize.IsEmpty && title.Close.IsEmpty;

    internal static RECT KakaoCaptionBounds(TITLEBARINFOEX title, RECT visible, float scale)
    {
        RECT close = title.Close;
        if (Math.Abs(close.Width - 24 * scale) > 3 * scale ||
            Math.Abs(close.Height - 24 * scale) > 3 * scale ||
            Math.Abs(visible.Right - close.Right - 6 * scale) > 3 * scale ||
            Math.Abs(close.Top - visible.Top - 6 * scale) > 3 * scale ||
            Math.Abs(close.Left - title.Maximize.Left - 22 * scale) > 3 * scale ||
            Math.Abs(title.Maximize.Left - title.Minimize.Left - 22 * scale) > 3 * scale)
            return default;

        // KakaoTalk reports a 22-DIP pitch, but its three visible buttons use 28 DIP.
        return KakaoButtonGroup(visible, scale, close.Left + close.Width / 2, close.Top, close.Bottom);
    }

    internal static RECT KakaoButtonGroup(RECT visible, float scale, int center, int top, int bottom)
    {
        int left = center - (int)Math.Round(70 * scale);
        int right = center + (int)Math.Round(14 * scale);
        return left >= visible.Left && right <= visible.Right && bottom <= visible.Bottom
            ? new RECT(left, top, right, bottom) : default;
    }

    internal static RECT ExplorerCaptionBounds(TITLEBARINFOEX title, RECT visible, float scale, out bool hasMin, out bool hasMax)
    {
        static bool Reported(RECT b, uint state) =>
            !b.IsEmpty && (state & (STATE_SYSTEM_INVISIBLE | STATE_SYSTEM_OFFSCREEN)) == 0;

        hasMin = Reported(title.Minimize, title.MinimizeState);
        hasMax = Reported(title.Maximize, title.MaximizeState);
        RECT close = title.Close;
        if (!Reported(close, title.CloseState)) return default;

        RECT cover = close;
        foreach (var b in new[] { hasMax ? title.Maximize : close, hasMin ? title.Minimize : close })
        {
            if (b.Right < cover.Left - 2 * scale || b.Right > close.Right ||
                Math.Abs(b.Top - close.Top) > 2 * scale || Math.Abs(b.Bottom - close.Bottom) > 2 * scale)
                return default;
            cover = new RECT(Math.Min(cover.Left, b.Left), Math.Min(cover.Top, b.Top),
                cover.Right, Math.Max(cover.Bottom, b.Bottom));
        }

        return cover.Left >= visible.Left && cover.Right >= visible.Right - 38 * scale &&
            cover.Right <= visible.Right + 2 * scale && cover.Top >= visible.Top - 16 * scale &&
            cover.Top <= visible.Top + 12 * scale && cover.Width <= 240 * scale &&
            cover.Height >= 10 * scale && cover.Height <= 60 * scale ? cover : default;
    }

    private static long RetryDelay(int misses) => Math.Min(2000L << Math.Min(misses, 5), 60_000);

    private static Probe RunProbe(IntPtr hwnd, RECT frame, ProbeKey key)
    {
        var notFound = new Probe(key, default, false, false, Environment.TickCount64);
        var limit = Stopwatch.GetTimestamp();
        int Dip(int value) => Math.Max(1, (int)Math.Round(value * key.Dpi / 96.0));
        int Hit(int x, int y)
        {
            if (x is < short.MinValue or > short.MaxValue || y is < short.MinValue or > short.MaxValue ||
                Stopwatch.GetElapsedTime(limit).TotalMilliseconds >= 45)
                return int.MinValue;
            IntPtr ok = SendMessageTimeout(hwnd, WM_NCHITTEST, IntPtr.Zero, MakeLParam(x, y),
                SMTO_BLOCK | SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, 18, out IntPtr result);
            return ok == IntPtr.Zero ? int.MinValue : (int)result.ToInt64();
        }

        int step = Dip(5);
        int right = frame.Right - 1;
        int scanLimit = Math.Max(frame.Left, frame.Right - Dip(240));
        int topLimit = Math.Min(frame.Bottom, frame.Top + Dip(80));
        foreach (int offset in new[] { 10, 22, 35, 5, 47 })
        {
            int y = frame.Top + Dip(offset);
            if (y >= topLimit) continue;
            int close = int.MinValue;
            for (int x = right, stop = Math.Max(scanLimit, right - Dip(76)); x >= stop; x -= step)
            {
                int hit = Hit(x, y);
                if (hit == int.MinValue) return notFound with { TimedOut = true };
                if (hit == HTCLOSE)
                {
                    close = x;
                    break;
                }
                if (hit is HTMINBUTTON or HTMAXBUTTON) break;
            }
            if (close == int.MinValue) continue;

            var centers = new List<(int X, int Code)>(3);
            int edge = close, left = close, code = HTCLOSE, runRight = close;
            bool valid = true;
            for (int x = close - step; x >= scanLimit; x -= step)
            {
                int hit = Hit(x, y);
                if (hit == int.MinValue) return notFound with { TimedOut = true };
                if (hit == code)
                {
                    left = x;
                    continue;
                }
                centers.Add(((left + runRight) / 2, code));
                if (hit is not (HTMINBUTTON or HTMAXBUTTON)) break;
                if (hit == HTMAXBUTTON && code != HTCLOSE || hit == HTMINBUTTON && code == HTMINBUTTON)
                {
                    valid = false;
                    break;
                }
                code = hit;
                left = runRight = x;
            }
            if (centers.Count == 0 || !valid || !key.Caption && centers.Count != 3) continue;
            if (left <= scanLimit + step) continue;

            for (int x = edge + 1; x <= right && x < close + step; x++)
            {
                int hit = Hit(x, y);
                if (hit == int.MinValue) return notFound with { TimedOut = true };
                if (hit != HTCLOSE) break;
                edge = x;
            }
            int leftSample = left;
            for (int x = leftSample - 1; x >= scanLimit && x > leftSample - step; x--)
            {
                int hit = Hit(x, y);
                if (hit == int.MinValue) return notFound with { TimedOut = true };
                if (hit != code) break;
                left = x;
            }

            int top = y, bottom = y + 1;
            int verticalStep = Dip(2);
            bool RowMatches(int row)
            {
                foreach (var center in centers)
                {
                    int hit = Hit(center.X, row);
                    if (hit == int.MinValue) throw new TimeoutException();
                    if (hit != center.Code) return false;
                }
                return true;
            }

            try
            {
                for (int row = y - verticalStep; row >= frame.Top && RowMatches(row); row -= verticalStep) top = row;
                for (int row = y + verticalStep; row < topLimit && RowMatches(row); row += verticalStep) bottom = row + 1;
                if (top - frame.Top < verticalStep && RowMatches(frame.Top)) top = frame.Top;
                if (bottom < topLimit && RowMatches(bottom)) bottom++;
            }
            catch (TimeoutException)
            {
                return notFound with { TimedOut = true };
            }
            if (bottom - top < Dip(12) || top > frame.Top + Dip(34)) continue;

            return new Probe(key, new RECT(left - frame.Right, top - frame.Top, edge + 1 - frame.Right, bottom - frame.Top),
                centers.Exists(static center => center.Code == HTMINBUTTON),
                centers.Exists(static center => center.Code == HTMAXBUTTON), notFound.Time);
        }
        return notFound;
    }

    // ---------------------------------------------------------------- colour

    /// <summary>Reads the title bar colour just left of the caption buttons, if that spot is visible.</summary>
    private static Color? SampleTitleBar(IntPtr hwnd, Geometry geo)
    {
        int x = geo.Cover.Left - Math.Max(2, (int)(3 * geo.Scale)) - 1;
        int y = geo.Cover.Top + geo.Cover.Height / 3;

        IntPtr at = WindowFromPoint(new POINT(x, y));
        if (at == IntPtr.Zero || GetAncestor(at, GA_ROOT) != hwnd) return null;

        IntPtr dc = GetDC(IntPtr.Zero);
        uint c = GetPixel(dc, x, y);
        ReleaseDC(IntPtr.Zero, dc);
        if (c == CLR_INVALID) return null;
        return Color.FromArgb((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF));
    }

    private static Color DefaultTitleBarColor()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int light && light == 0)
                return Color.FromArgb(0x20, 0x20, 0x20);
        }
        catch { }
        return Color.FromArgb(0xF3, 0xF3, 0xF3);
    }
}
