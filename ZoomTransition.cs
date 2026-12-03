using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using static TrafficLight.Native;

namespace TrafficLight;

internal static class ZoomTransition
{
    private const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
    private const uint SPI_GETUIEFFECTS = 0x103E;
    private const int SM_CXSIZEFRAME = 32;
    private const int SM_CYSIZEFRAME = 33;
    private const int SM_CXPADDEDBORDER = 92;
    private const uint PW_RENDERFULLCONTENT = 2;
    private const int Fallback = 4;
    private const int DurationMs = 220;
    private static int inProgress;

    private sealed record Request(long Window, uint ProcessId, uint ThreadId, long Foreground, bool Maximized,
        int Left, int Top, int Right, int Bottom, int Color, int CornerRadius, float Scale,
        bool CanMinimize, bool CanMaximize, bool CloseOnly, CaptionDesign? Design, Guid Token)
    {
        [JsonIgnore] public IntPtr Target => new(Window);
        public int ShowCommand => Maximized ? SW_RESTORE : SW_MAXIMIZE;
        public string EventName => $@"Local\WindowsTrafficLight.Zoom.{Token:N}";
        public bool MatchesWindow() =>
            GetWindowThreadProcessId(Target, out uint pid) == ThreadId && pid == ProcessId;

        public bool CanStart()
        {
            var active = GetForegroundWindow();
            return (active == Target || active.ToInt64() == Foreground) && MatchesWindow() &&
                IsWindowVisible(Target) && !IsIconic(Target) && !IsHungAppWindow(Target) &&
                IsZoomed(Target) == Maximized && !IsCloaked(Target) && (ExStyle(Target) & WS_EX_TOPMOST) == 0;
        }

        public void RestoreSource()
        {
            if (MatchesWindow())
                ShowWindowAsync(Target, SW_SHOWNA);
        }

        public void ToggleNormally()
        {
            if (MatchesWindow() && IsWindowVisible(Target) && !IsIconic(Target) && IsZoomed(Target) == Maximized)
                PostMessage(Target, WM_SYSCOMMAND, (IntPtr)(Maximized ? SC_RESTORE : SC_MAXIMIZE), IntPtr.Zero);
        }
    }

    public static bool TryStart(IntPtr target, OverlayState state)
    {
        if (!state.Visible || state.Topmost ||
            !GetSystemParameter(SPI_GETCLIENTAREAANIMATION, 0, out int animate, 0) || animate == 0 ||
            !GetSystemParameter(SPI_GETUIEFFECTS, 0, out int effects, 0) || effects == 0)
            return false;

        uint thread = GetWindowThreadProcessId(target, out uint pid);
        if (thread == 0 || pid == 0 || Environment.ProcessPath == null) return false;
        if (Interlocked.CompareExchange(ref inProgress, 1, 0) != 0) return true;

        RECT b = state.Bounds;
        var request = new Request(target.ToInt64(), pid, thread, GetForegroundWindow().ToInt64(), state.Maximized,
            b.Left, b.Top, b.Right, b.Bottom, state.Background.ToArgb(), state.CornerRadius, state.Scale,
            state.CanMinimize, state.CanMaximize, state.CloseOnly, state.Design, Guid.NewGuid());
        _ = Task.Run(() => StartWorker(request));
        return true;
    }

    private static void StartWorker(Request request)
    {
        EventWaitHandle? armed = null;
        try
        {
            armed = new EventWaitHandle(false, EventResetMode.ManualReset, request.EventName);
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            start.ArgumentList.Add("--animate-zoom");
            start.ArgumentList.Add(JsonSerializer.Serialize(request));
            using var worker = Process.Start(start);
            if (worker == null)
            {
                request.ToggleNormally();
                return;
            }

            if (!worker.WaitForExit(2200))
            {
                try { worker.Kill(); }
                catch (InvalidOperationException) { } // Exited while the timeout elapsed.
                worker.WaitForExit(350);
            }
            if (worker.HasExited && worker.ExitCode == 0) return;
            if (armed.WaitOne(0)) request.RestoreSource();
            else request.ToggleNormally();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (armed?.WaitOne(0) == true) request.RestoreSource();
            else request.ToggleNormally();
        }
        finally
        {
            armed?.Dispose();
            Volatile.Write(ref inProgress, 0);
        }
    }

    public static int Run(string serialized)
    {
        Request? request;
        try { request = JsonSerializer.Deserialize<Request>(serialized); }
        catch (JsonException) { return Fallback; }
        if (request is null || request.Token == Guid.Empty || !request.MatchesWindow() ||
            !EventWaitHandle.TryOpenExisting(request.EventName, out var armed)) return Fallback;
        using (armed)
        {
            try { return Run(request, armed); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ExternalException or OutOfMemoryException)
            {
                return Fallback;
            }
        }
    }

    private static int Run(Request request, EventWaitHandle armed)
    {
        if (!request.CanStart()) return Fallback;
        IntPtr target = request.Target;
        var monitor = Screen.FromHandle(target);
        var frame = FrameBounds(target);
        var from = Rectangle.Intersect(Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom), monitor.WorkingArea);
        var caption = Rectangle.FromLTRB(request.Left, request.Top, request.Right, request.Bottom);
        var placement = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (caption.Width < 20 || caption.Height < 10 || !from.Contains(caption) || !GetWindowPlacement(target, ref placement))
            return Fallback;

        Rectangle to = request.Maximized ? RestoreFrame(target, placement.NormalPosition, monitor) : monitor.WorkingArea;
        if (to.Width < 160 || to.Height < 100 || (long)to.Width * to.Height > 16_000_000 ||
            !monitor.Bounds.Contains(to) || from == to) return Fallback;

        using var image = Capture(request, from);
        if (image == null || !request.CanStart() || !frame.Equals(FrameBounds(target))) return Fallback;
        using var scene = new Scene(image);
        if (!scene.Draw(from)) return Fallback;
        ShowWindow(scene.Handle, SW_SHOWNOACTIVATE);
        SetWindowPos(scene.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        Application.DoEvents();
        DwmFlush();
        if (!request.CanStart() || !frame.Equals(FrameBounds(target))) return 0;

        bool completed = false;
        armed.Set();
        try
        {
            if (!ShowWindowAsync(target, SW_HIDE) || !WaitFor(() => !IsWindowVisible(target), 85))
                return Fallback;

            IntPtr foreground = GetForegroundWindow();
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < DurationMs && request.MatchesWindow() && !IsWindowVisible(target))
            {
                IntPtr active = GetForegroundWindow();
                if (active != IntPtr.Zero && foreground != IntPtr.Zero && active != foreground && active != target)
                    return 0; // The user switched away. The finally block reveals the original window.
                if (!scene.Draw(Interpolate(from, to, clock.Elapsed.TotalMilliseconds / DurationMs)))
                    return Fallback;
                Application.DoEvents();
                Thread.Sleep(10);
            }
            if (!scene.Draw(to)) return Fallback;
            if (!request.MatchesWindow() || IsWindowVisible(target))
            {
                completed = true;
                return 0;
            }
            if (!ShowWindowAsync(target, request.ShowCommand) ||
                !WaitFor(() => IsWindowVisible(target) && IsZoomed(target) != request.Maximized, 200))
                return Fallback;

            // Give the tracker a frame to put the clickable buttons on the real window.
            Thread.Sleep(45);
            completed = true;
            return 0;
        }
        finally
        {
            if (!completed) request.RestoreSource();
        }
    }

    private static bool WaitFor(Func<bool> ready, int ms)
    {
        var timer = Stopwatch.StartNew();
        while (!ready() && timer.ElapsedMilliseconds < ms)
        {
            Application.DoEvents();
            Thread.Sleep(6);
        }
        return ready();
    }

    private static Rectangle RestoreFrame(IntPtr target, RECT normal, Screen screen)
    {
        uint dpi = GetDpiForWindow(target);
        if (dpi == 0) return Rectangle.Empty;
        int x = screen.WorkingArea.Left - screen.Bounds.Left;
        int y = screen.WorkingArea.Top - screen.Bounds.Top;
        var windowClass = new System.Text.StringBuilder(64);
        if (GetClassName(target, windowClass, windowClass.Capacity) != 0 &&
            WindowTracker.IsKakaoCaption(windowClass.ToString(), Style(target)))
            return Rectangle.FromLTRB(normal.Left + x, normal.Top + y, normal.Right + x, normal.Bottom + y);

        int padding = GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi);
        int side = Math.Max(0, GetSystemMetricsForDpi(SM_CXSIZEFRAME, dpi) + padding - 1);
        int bottom = Math.Max(0, GetSystemMetricsForDpi(SM_CYSIZEFRAME, dpi) + padding - 1);
        return Rectangle.FromLTRB(normal.Left + x + side, normal.Top + y, normal.Right + x - side, normal.Bottom + y - bottom);
    }

    internal static Rectangle Interpolate(Rectangle start, Rectangle end, double progress)
    {
        double t = Math.Clamp(progress, 0, 1);
        double ease = t * t * (3 - 2 * t);
        int Blend(int a, int b) => (int)Math.Round(a + (b - a) * ease);
        return Rectangle.FromLTRB(Blend(start.Left, end.Left), Blend(start.Top, end.Top),
            Blend(start.Right, end.Right), Blend(start.Bottom, end.Bottom));
    }

    private static Bitmap? Capture(Request request, Rectangle from)
    {
        if (!GetWindowRect(request.Target, out RECT outer) || outer.Width is < 160 or > 6000 ||
            outer.Height is < 100 or > 4000 || (long)outer.Width * outer.Height > 16_000_000)
            return null;

        var source = new Rectangle(from.Left - outer.Left, from.Top - outer.Top, from.Width, from.Height);
        if (!new Rectangle(0, 0, outer.Width, outer.Height).Contains(source)) return null;
        using var full = new Bitmap(outer.Width, outer.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(full))
        {
            // A failed or empty GPU capture leaves the sentinel in the bitmap.
            graphics.Clear(Color.Magenta);
            IntPtr dc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(request.Target, dc, PW_RENDERFULLCONTENT)) return null;
            }
            finally { graphics.ReleaseHdc(dc); }
        }

        int visibleSamples = 0;
        for (int y = 1; y <= 5; y++)
        for (int x = 1; x <= 5; x++)
        {
            var c = full.GetPixel(source.Left + x * source.Width / 6, source.Top + y * source.Height / 6);
            if (c.ToArgb() != Color.Magenta.ToArgb() && (c.R > 8 || c.G > 8 || c.B > 8))
                visibleSamples++;
        }
        if (visibleSamples < 4) return null;

        // Bake the same button design into the window image so both use one transform.
        var patch = new RECT(request.Left, request.Top, request.Right, request.Bottom);
        var caption = new OverlayState(true, patch, Color.FromArgb(request.Color), true, request.Maximized,
            request.CanMinimize, request.CanMaximize, request.CloseOnly, request.CornerRadius, request.Scale, false, request.Design);
        using var rendered = TrafficLightRenderer.Render(caption, TrafficLightRenderer.Layout(caption), -1, false);
        using (var graphics = Graphics.FromImage(full))
            graphics.DrawImageUnscaled(rendered, request.Left - outer.Left, request.Top - outer.Top);
        return full.Clone(source, PixelFormat.Format32bppRgb);
    }

    private sealed class Scene : NativeWindow, IDisposable
    {
        private readonly Bitmap image;

        public Scene(Bitmap image)
        {
            this.image = image;
            CreateHandle(new CreateParams
            {
                Caption = "TrafficLight Zoom Transition",
                Style = unchecked((int)WS_POPUP),
                ExStyle = (int)(WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST),
                Width = 1,
                Height = 1,
            });
        }

        public bool Draw(Rectangle bounds)
        {
            using var frame = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(frame))
                graphics.DrawImage(image, 0, 0, frame.Width, frame.Height);
            return Overlay.PaintLayer(Handle, frame, bounds.Left, bounds.Top);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WM_NCHITTEST)
                message.Result = (IntPtr)HTTRANSPARENT;
            else
                base.WndProc(ref message);
        }

        public void Dispose() => DestroyHandle();
    }
}
