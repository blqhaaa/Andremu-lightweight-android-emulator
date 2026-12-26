using System.Diagnostics;

namespace Andremu;

/// <summary>Sends taps and swipes through ADB over a still capture, for use when the
/// emulator window stops accepting input. Captures only on open and Refresh.</summary>
internal sealed class DirectControlForm : Form
{
    readonly Guest guest;
    readonly Preview preview;
    readonly Label status = new() { Dock = DockStyle.Bottom, Height = 44, TextAlign = ContentAlignment.MiddleLeft };
    readonly FlowLayoutPanel tools = new() { Dock = DockStyle.Top, Height = 44 };
    readonly Stopwatch held = new();
    Point? start;
    bool busy;

    /// <summary>Takes ownership of the image.</summary>
    public DirectControlForm(Guest guest, Bitmap image, bool dark)
    {
        this.guest = guest;
        preview = new Preview(image) { Dock = DockStyle.Fill, Cursor = Cursors.Hand };
        Text = "ANDREMU   /   Direct control";
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = new Padding(12);
        MinimumSize = new Size(360, 420);
        ClientSize = new Size(480, 760);
        if (!SystemInformation.HighContrast)
        {
            BackColor = dark ? Color.FromArgb(16, 16, 16) : Color.FromArgb(250, 250, 250);
            ForeColor = dark ? Color.WhiteSmoke : Color.FromArgb(18, 18, 18);
        }
        tools.Controls.AddRange([
            Tool("Refresh", RefreshAsync),
            Tool("Back", () => guest.KeyAsync(4)),
            Tool("Home", () => guest.KeyAsync(3))
        ]);
        status.Text = "Click to tap or drag to swipe. Choose Refresh to see changes.";
        preview.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            start = e.Location;
            held.Restart();
        };
        preview.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || start is not Point from) return;
            start = null;
            if (FromDrag(preview.View, from, e.Location, held.ElapsedMilliseconds, SystemInformation.DragSize) is Gesture gesture)
                Do(() => guest.SendGestureAsync(gesture, preview.Screen.Size));
        };
        Controls.AddRange([preview, tools, status]);
    }

    /// <summary>Returns null when either end is outside the preview. The key is unused.</summary>
    internal static Gesture? FromDrag(Rectangle view, Point from, Point to, long ms, Size slop)
    {
        if (Gesture.Normalize(view, from) is not PointF a || Gesture.Normalize(view, to) is not PointF b) return null;
        bool moved = Math.Abs(to.X - from.X) > slop.Width || Math.Abs(to.Y - from.Y) > slop.Height;
        if (!moved) b = a;
        int duration = !moved && ms < 400 ? 0 : (int)Math.Clamp(ms, 60, 3000);
        return new Gesture(Keys.Space, a.X, a.Y, b.X, b.Y, duration);
    }

    Button Tool(string text, Func<Task> click)
    {
        var button = new Button { Text = text, Width = 96, Height = 34, FlatStyle = FlatStyle.Flat };
        button.Click += (_, _) => Do(click);
        return button;
    }

    async void Do(Func<Task> action)
    {
        if (busy) return; // Never queue input behind a slow command.
        busy = true;
        status.Text = "Sending…";
        try
        {
            await action();
            if (!IsDisposed) status.Text = action == RefreshAsync ? "Preview updated." : "Sent. Choose Refresh to see changes.";
        }
        catch (Exception ex) { if (!IsDisposed) status.Text = ex.Message; }
        finally { busy = false; }
    }

    async Task RefreshAsync()
    {
        var next = await guest.CaptureMapAsync();
        if (IsDisposed) { next.Dispose(); return; }
        start = null; // The old press may refer to a different orientation.
        var old = preview.Screen;
        preview.Screen = next;
        old.Dispose();
        preview.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) preview.Screen.Dispose();
        base.Dispose(disposing);
    }

    sealed class Preview : Panel
    {
        public Bitmap Screen { get; set; }
        public Rectangle View => Gesture.Fit(ClientSize, Screen.Size);
        public Preview(Bitmap screen)
        {
            Screen = screen;
            DoubleBuffered = ResizeRedraw = true;
            BackColor = Color.FromArgb(15, 15, 15);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (!View.IsEmpty) e.Graphics.DrawImage(Screen, View);
            base.OnPaint(e);
        }
    }
}
