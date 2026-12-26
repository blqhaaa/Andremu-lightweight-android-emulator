namespace Andremu;

/// <summary>One-shot capture for placement. The emulator owns the live display.
/// Only this focused form can send a binding. No hooks or polling.</summary>
internal sealed class KeymapEditor : Form
{
    readonly Guest guest;
    readonly string package;
    readonly string directory;
    readonly MapCanvas canvas = new() { Dock = DockStyle.Fill, Cursor = Cursors.Cross };
    readonly Label status = new() { Dock = DockStyle.Bottom, Height = 50, TextAlign = ContentAlignment.MiddleLeft };
    readonly ComboBox action = new() { Width = 214, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly NumericUpDown duration = new() { Width = 88, Minimum = 60, Maximum = 3000, Increment = 20, Value = 280 };
    readonly ListBox list = new() { Width = 214, Height = 104, IntegralHeight = false };
    readonly Button pad;
    readonly Button refresh;
    readonly FlowLayoutPanel tools = new() { Width = 264, Padding = new(12, 0, 0, 0), Dock = DockStyle.Right, AutoScroll = true };
    Dictionary<Keys, Gesture> map = [];
    Keys selected = Keys.None;
    PointF? start;
    bool playing, busy, changed;
    readonly Bitmap initial;
    string Profile => KeymapStore.Profile(directory, package, canvas.ScreenImage.Size);

    public KeymapEditor(Guest guest, string package, string directory, Bitmap image)
    {
        this.guest = guest;
        this.package = package;
        this.directory = directory;
        initial = image;
        Text = "ANDREMU   /   Key mapping   /   " + package;
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = new Padding(12);
        MinimumSize = new Size(640, 450);
        ClientSize = new Size(820, 620);
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        canvas.ScreenImage = image;
        canvas.Paint += PaintMap;
        canvas.MouseDown += (_, e) => start = Gesture.Normalize(canvas.View, e.Location);
        canvas.MouseUp += Place;
        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedItem is Gesture gesture) SelectKey(gesture.Key);
        };
        action.Items.AddRange(["Tap", "Hold", "Swipe", "WASD directional swipes"]);
        action.SelectedIndex = 0;
        var opacity = new TrackBar
        {
            Width = 214,
            Minimum = 20,
            Maximum = 100,
            Value = 90,
            TickStyle = TickStyle.None,
            AutoSize = false,
            Height = 28,
            AccessibleName = "Marker opacity"
        };
        opacity.ValueChanged += (_, _) =>
        {
            canvas.MarkerOpacity = opacity.Value * 255 / 100;
            canvas.Invalidate();
        };
        pad = Tool("Use focused pad", 214, (_, _) => TogglePad());
        refresh = Tool("Refresh capture", 214, async (_, _) => await RefreshCaptureAsync());
        tools.Controls.AddRange([
            pad, refresh, Hint("1    Press a letter, digit, arrow or Space. Choose a gesture.", 44),
            action, duration, Hint("ms  •  hold / drag", 32, 118),
            Hint("2    Click or drag on the capture. Click the centre for WASD.", 44),
            list, Tool("Remove", 104, (_, _) =>
            {
                if (map.Remove(selected)) Edit();
            }),
            Tool("Save", 104, (_, _) => Save()),
            Tool("Import…", 104, (_, _) => Transfer(false)),
            Tool("Export…", 104, (_, _) => Transfer(true)),
            Hint("Marker opacity", 24), opacity
        ]);
        Controls.AddRange([canvas, tools, status]);
        action.SelectionChangeCommitted += (_, _) => BeginInvoke(() => pad.Focus());
        Load += (_, _) =>
        {
            if (SystemInformation.HighContrast) return;
            bool dark = Owner?.BackColor.GetBrightness() < 0.4f;
            BackColor = dark ? Color.FromArgb(16, 16, 16) : Color.FromArgb(250, 250, 250);
            ForeColor = dark ? Color.WhiteSmoke : Color.FromArgb(18, 18, 18);
            foreach (Control control in tools.Controls)
            {
                if (control is Label or TrackBar) continue;
                control.BackColor = dark ? Color.FromArgb(25, 25, 25) : Color.White;
                control.ForeColor = ForeColor;
                if (control is not Button button) continue;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = dark ? Color.FromArgb(56, 56, 56) : Color.FromArgb(215, 215, 215);
            }
            pad.BackColor = Color.FromArgb(0, 0, 0);
            pad.ForeColor = Color.White;
        };
        LoadMap();
        Deactivate += (_, _) => { if (playing) TogglePad(); };
        FormClosing += (_, e) => e.Cancel = !ConfirmChanges();
    }

    static Button Tool(string text, int width, EventHandler click)
    {
        var b = new Button { Text = text, Width = width, Height = 34, FlatStyle = FlatStyle.System };
        b.Click += click;
        return b;
    }

    static Label Hint(string text, int height, int width = 214) =>
        new() { Text = text, Width = width, Height = height, TextAlign = ContentAlignment.MiddleLeft };

    void TogglePad()
    {
        playing = !playing;
        foreach (Control tool in tools.Controls) tool.Enabled = tool == pad || !playing;
        pad.Text = playing ? "Stop pad   (Esc)" : "Use focused pad";
        pad.Focus();
        status.Text = playing
            ? "Keys go to the current Android screen. Switching windows turns the pad off. Press Esc to edit."
            : "Editing a still capture. Refresh after rotation, display changes or switching apps.";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && playing) { TogglePad(); return true; }
        if (Gesture.Allowed(keyData) && (playing || !(duration.ContainsFocus || action.ContainsFocus)))
        {
            if (playing)
            {
                // Bit 30 of WM_KEYDOWN indicates an auto-repeat.
                if ((msg.LParam.ToInt64() & (1L << 30)) == 0 &&
                    map.TryGetValue(keyData, out var gesture)) Send(gesture);
            }
            else SelectKey(keyData);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    async void Send(Gesture gesture)
    {
        if (busy) return; // Never enqueue a stale gesture behind a long swipe.
        busy = true;
        try
        {
            await guest.SendGestureAsync(gesture, canvas.ScreenImage.Size);
            if (!IsDisposed && playing) status.Text = $"Sent {gesture}     •     Esc to edit";
        }
        catch (Exception ex) { if (!IsDisposed) status.Text = ex.Message; }
        finally { busy = false; }
    }

    void SelectKey(Keys key)
    {
        selected = key;
        status.Text = $"{key} selected. Click the capture to place or replace the binding.";
        canvas.Invalidate();
    }

    void Place(object? sender, MouseEventArgs e)
    {
        pad.Focus();
        if (playing || e.Button != MouseButtons.Left || start is not PointF a ||
            Gesture.Normalize(canvas.View, e.Location) is not PointF b) return;
        int ms = (int)duration.Value;
        if (action.SelectedIndex == 3)
        {
            foreach (var (key, dx, dy) in new[] { (Keys.W, 0, -1), (Keys.A, -1, 0), (Keys.S, 0, 1), (Keys.D, 1, 0) })
            {
                float radius = Math.Min(canvas.View.Width, canvas.View.Height) * .12f;
                map[key] = new(key, a.X, a.Y, Math.Clamp(a.X + dx * radius / canvas.View.Width, 0, 1),
                    Math.Clamp(a.Y + dy * radius / canvas.View.Height, 0, 1), ms);
            }
        }
        else
        {
            if (selected == Keys.None) { status.Text = "Select a key first."; return; }
            if (action.SelectedIndex != 2) b = a;
            map[selected] = new(selected, a.X, a.Y, b.X, b.Y, action.SelectedIndex == 0 ? 0 : ms);
        }
        Edit();
    }

    void PaintMap(object? sender, PaintEventArgs e)
    {
        var view = canvas.View;
        if (view.IsEmpty) return;
        e.Graphics.SetClip(view);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int r = LogicalToDeviceUnits(15);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        foreach (var g in map.Values)
        {
            Point from = Gesture.Pixel(view, g.X, g.Y), to = Gesture.Pixel(view, g.EndX, g.EndY);
            var color = Color.FromArgb(canvas.MarkerOpacity, g.Key == selected ? Color.White : Color.Silver);
            using var brush = new SolidBrush(color);
            using var pen = new Pen(color, LogicalToDeviceUnits(3));
            e.Graphics.DrawLine(pen, from, to);
            e.Graphics.FillEllipse(brush, from.X - 4, from.Y - 4, 8, 8);
            Rectangle badge = new(to.X - r, to.Y - r, r * 2, r * 2);
            e.Graphics.FillEllipse(brush, badge);
            var label = g.Key switch
            {
                Keys.Space => "␣",
                Keys.Up => "↑",
                Keys.Down => "↓",
                Keys.Left => "←",
                Keys.Right => "→",
                _ => g.Key.ToString()[^1..]
            };
            e.Graphics.DrawString(label, Font, Brushes.Black, badge, fmt);
        }
    }

    void Edit(bool dirty = true)
    {
        changed = dirty;
        list.Items.Clear();
        list.Items.AddRange(map.Values.OrderBy(x => x.Key).ToArray());
        status.Text = dirty ? "Unsaved changes. Save to keep this profile."
            : "Still capture. Refresh after rotation or display changes. Portrait and landscape profiles are separate.";
        canvas.Invalidate();
    }

    void LoadMap()
    {
        map = [];
        selected = Keys.None;
        try { if (File.Exists(Profile)) map = KeymapStore.Load(Profile); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Cannot read bindings"); }
        Edit(false);
    }

    bool Save()
    {
        try
        {
            KeymapStore.Save(Profile, map.Values);
            changed = false;
            status.Text = $"Saved {map.Count} bindings for {package}.";
            return true;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Cannot save bindings"); return false; }
    }

    bool ConfirmChanges() => !changed || MessageBox.Show(this, "Save this profile before continuing?",
        "Key mapping", MessageBoxButtons.YesNoCancel) switch
    {
        DialogResult.Yes => Save(),
        DialogResult.No => true,
        _ => false
    };

    void Transfer(bool export)
    {
        using FileDialog dialog = export ? new SaveFileDialog() : new OpenFileDialog();
        dialog.Filter = "Key mapping (*.json)|*.json";
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            if (export) KeymapStore.Save(dialog.FileName, map.Values);
            else if (ConfirmChanges())
            {
                var imported = KeymapStore.Load(dialog.FileName);
                map = imported;
                Edit();
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Profile transfer"); }
    }

    async Task RefreshCaptureAsync()
    {
        if (busy || !ConfirmChanges()) return;
        busy = true;
        tools.Enabled = canvas.Enabled = false;
        try
        {
            var next = await guest.CaptureMapAsync();
            if (IsDisposed) { next.Dispose(); return; }
            if (canvas.ScreenImage != initial) canvas.ScreenImage.Dispose();
            canvas.ScreenImage = next;
            LoadMap();
        }
        catch (Exception ex) { if (!IsDisposed) status.Text = ex.Message; }
        finally
        {
            busy = false;
            if (!IsDisposed) tools.Enabled = canvas.Enabled = true;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && canvas.ScreenImage != initial) canvas.ScreenImage?.Dispose();
        base.Dispose(disposing);
    }

    sealed class MapCanvas : Panel
    {
        public Bitmap ScreenImage { get; set; } = null!;
        public int MarkerOpacity { get; set; } = 230;
        public Rectangle View => Gesture.Fit(ClientSize, ScreenImage.Size);
        public MapCanvas() { DoubleBuffered = ResizeRedraw = true; BackColor = Color.FromArgb(15, 15, 15); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (!View.IsEmpty) e.Graphics.DrawImage(ScreenImage, View);
            base.OnPaint(e);
        }
    }
}
