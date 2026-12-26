using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Andremu;

public sealed class PlayerWindow : IDisposable
{
    readonly Session session;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 350 };
    readonly CancellationTokenSource lifetime = new();
    readonly Hud hud = new();
    nint window, savedStyle;
    int pid;
    Placement saved;
    bool sampling, registered, disposed;
    long nextSample, lastFrame;
    string? package;
    public bool Fullscreen { get; private set; }
    public bool Overlay { get; private set; }

    public PlayerWindow(Session session)
    {
        this.session = session;
        timer.Tick += (_, _) => Update();
        hud.Exit += Leave;
    }

    bool Owned()
    {
        try
        {
            if (window == 0 || !session.Active || session.Process is not { HasExited:false } p || p.Id != pid) return false;
            GetWindowThreadProcessId(window, out int actual);
            return pid == actual;
        }
        catch (InvalidOperationException) { return false; }
    }

    void Bind()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Owned()) return;
        Reset();
        var process = session.Process ?? throw new InvalidOperationException("Start the Android player first.");
        process.Refresh();
        pid = process.Id;
        window = process.MainWindowHandle;
        if (!Owned() || !IsWindowVisible(window))
            throw new InvalidOperationException("Restore the Android player window and retry.");
    }

    public void ToggleFullscreen()
    {
        Bind();
        if (Fullscreen) { Leave(); return; }
        saved = new Placement { Size = Marshal.SizeOf<Placement>() };
        savedStyle = GetWindowLongPtrW(window, -16);
        if (savedStyle == 0 || !GetWindowPlacement(window, ref saved)) throw new System.ComponentModel.Win32Exception();
        if (!RegisterHotKey(hud.Handle, 1, 0x4000, (uint)Keys.F11))
            throw new InvalidOperationException("F11 is unavailable. Close the other app using this shortcut and retry.");
        registered = Fullscreen = true;
        try
        {
            var bounds = Screen.FromHandle(window).Bounds;
            ShowWindow(window, 9);
            var style = savedStyle & ~0x00CF0000; // WS_OVERLAPPEDWINDOW
            if (SetWindowLongPtrW(window, -16, style) == 0 ||
                !SetWindowPos(window, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0024))
                throw new System.ComponentModel.Win32Exception();
            SetForegroundWindow(window);
            timer.Start();
        }
        catch { Leave(); throw; }
    }

    void Leave()
    {
        if (Fullscreen && Owned())
        {
            SetWindowLongPtrW(window, -16, savedStyle);
            SetWindowPlacement(window, ref saved);
            SetWindowPos(window, 0, 0, 0, 0, 0, 0x0037);
        }
        Fullscreen = false;
        if (registered) UnregisterHotKey(hud.Handle, 1);
        registered = false;
        timer.Enabled = Overlay;
    }

    public void ToggleOverlay()
    {
        Bind();
        Overlay = !Overlay;
        hud.Hide();
        hud.Value = "UI FPS   N/A";
        package = null;
        lastFrame = nextSample = 0;
        timer.Enabled = Overlay || Fullscreen;
        Update();
    }

    void Reset()
    {
        Overlay = false;
        Leave();
        hud.Hide();
        window = 0;
    }

    void Update()
    {
        if (!Owned()) { Reset(); return; }
        bool focused = GetForegroundWindow() == window && !IsIconic(window);
        if (Fullscreen && registered && !focused)
        {
            UnregisterHotKey(hud.Handle, 1);
            registered = false;
        }
        if (Fullscreen && !registered && focused)
        {
            registered = RegisterHotKey(hud.Handle, 1, 0x4000, (uint)Keys.F11);
            if (!registered) Leave();
        }
        if (!Overlay || !focused || !session.Ready || !GetWindowRect(window, out var rect))
        {
            if (hud.Visible) hud.Hide();
            lastFrame = 0;
            hud.Value = "UI FPS   N/A";
            return;
        }
        var point = new Point(rect.Left + 18, rect.Top + (Fullscreen ? 16 : 48));
        if (hud.Location != point) hud.Location = point;
        if (!hud.Visible) hud.Show();
        if (!sampling && Environment.TickCount64 >= nextSample) _ = SampleAsync();
    }

    async Task SampleAsync()
    {
        sampling = true;
        string label = "UI FPS   N/A";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(4500);
            var focus = await session.AdbAsync(timeout.Token, "shell", "dumpsys", "window", "windows");
            var app = FocusedPackage(focus);
            if (app == null || !Overlay || disposed) return;
            var dump = await session.AdbAsync(timeout.Token, "shell", "dumpsys", "gfxinfo", app, "framestats");
            var (fps, last) = FrameRate(dump, app == package ? lastFrame : 0);
            package = app;
            lastFrame = last;
            if (fps.HasValue) label = $"UI FPS   {fps.Value:F1}";
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException
                                    or InvalidOperationException or System.ComponentModel.Win32Exception or InvalidDataException)
        { lastFrame = 0; }
        finally
        {
            if (!disposed && Overlay) hud.Value = label;
            nextSample = Environment.TickCount64 + 2250;
            sampling = false;
        }
    }

    internal static string? FocusedPackage(string text)
    {
        var match = Regex.Match(text, @"mCurrentFocus=Window\{[^\r\n}]*\s([A-Za-z][A-Za-z0-9_.]{0,254})/");
        return match.Success ? match.Groups[1].Value : null;
    }

    // Only the latest HWUI window batch. Do not mix independent surface clocks.
    internal static (double? Fps, long Last) FrameRate(string text, long previous)
    {
        var latest = new List<long>();
        foreach (var block in text.Split("---PROFILEDATA---").Skip(1))
        {
            var rows = block.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (rows.Length == 0 || !rows[0].StartsWith("Flags,", StringComparison.Ordinal)) continue;
            int column = Array.IndexOf(rows[0].Split(','), "FrameCompleted");
            if (column < 0) continue;
            var frames = new List<long>();
            foreach (var row in rows.Skip(1))
            {
                var fields = row.Split(',');
                if (fields.Length > column && fields[0] == "0" &&
                    long.TryParse(fields[column], out long ns) &&
                    ns is > 0 and < long.MaxValue && (frames.Count == 0 || ns > frames[^1])) frames.Add(ns);
            }
            if (frames.Count > 0 && (latest.Count == 0 || frames[^1] > latest[^1])) latest = frames;
        }
        if (latest.Count == 0) return (null, 0);
        long end = latest[^1];
        if (previous == 0 || end <= previous) return (null, end);
        int start = latest.FindIndex(ns => ns >= end - 1_000_000_000L && ns >= previous);
        if (latest.Count - start < 3 || end - latest[start] < 100_000_000L) return (null, end);
        return ((latest.Count - 1 - start) * 1e9 / (end - latest[start]), end);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        Reset();
        timer.Dispose();
        hud.Dispose();
        lifetime.Dispose();
    }

    sealed class Hud : Form
    {
        public event Action? Exit;
        readonly Label label = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        public string Value { set => label.Text = value; }
        public Hud()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(25, 30, 36);
            ForeColor = Color.White;
            Size = new Size(132, 32);
            Opacity = 0.94;
            Controls.Add(label);
        }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x080800A0;
                return cp;
            }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam == 1) { Exit?.Invoke(); return; }
            base.WndProc(ref m);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Placement
    { public int Size, Flags, Show; public Point Min, Max; public Rect Normal; }

    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint h, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint h, int id);
    [DllImport("user32.dll", SetLastError=true)] static extern bool GetWindowRect(nint h, out Rect rect);
    [DllImport("user32.dll", SetLastError=true)] static extern bool GetWindowPlacement(nint h, ref Placement placement);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(nint h, ref Placement placement);
    [DllImport("user32.dll", SetLastError=true)] static extern nint GetWindowLongPtrW(nint h, int index);
    [DllImport("user32.dll", SetLastError=true)] static extern nint SetWindowLongPtrW(nint h, int index, nint value);
    [DllImport("user32.dll", SetLastError=true)] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);
}
