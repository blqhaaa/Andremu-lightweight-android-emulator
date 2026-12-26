using System.Diagnostics;
using Microsoft.Win32;

namespace Andremu;

internal sealed partial class Shell : Form
{
    readonly Store store;
    Preferences prefs;
    List<Machine> machines;
    Machine? current;
    readonly Dictionary<string, Session> sessions = [];
    readonly Dictionary<string, Governor> governors = [];
    readonly System.Windows.Forms.Timer tick = new() { Interval = 3000 };
    readonly System.Windows.Forms.Timer screens = new() { Interval = 1000 };
    readonly Panel sidebar = new(), bar = new(), status = new(), body = new() { AutoScroll = true };
    readonly Label message = new(), state = new();
    readonly Button cancel = new();
    readonly string[] pages = ["Home", "Instances", "Apps", "Player", "Studio", "Snapshots", "Performance", "Setup", "Settings", "Diagnostics"];
    readonly string[] glyphs = ["\uE80F", "\uE8B2", "\uE71D", "\uE7F4", "\uE722", "\uE91B", "\uE9D9", "\uE896", "\uE713", "\uE9CE"];
    readonly List<Control> rows = [];
    readonly Dictionary<(float, bool, int), Font> fonts = [];
    readonly bool benchmark;
    string page;
    bool busy, closing;
    CancellationTokenSource? op;
    Session? Vm => current != null ? sessions.GetValueOrDefault(current.Id) : null;
    bool Active => Vm?.Active == true;
    bool Online => Vm?.Ready == true;
    Guest Android => Online ? new Guest(Vm!) : throw new InvalidOperationException("Start or resume Android first.");
    string State => Vm?.State ?? "Stopped";
    double startup;
    Color ink, muted, paper, surface, accent, tint, line;
    int U(int n) => (int)Math.Round(n * DeviceDpi / 96.0 * prefs.Scale / 100);
    int Gap => U(prefs.Compact ? 5 : 10);
    int W => Math.Max(U(380), body.ClientSize.Width - U(72));
    static readonly string Typeface = Environment.OSVersion.Version.Build>=22000 ? "Segoe UI Variable Text" : "Segoe UI";
    Font Face(float size = 10, bool strong = false)
    {
        if (!fonts.TryGetValue((size, strong, prefs.Scale), out var font))
            fonts[(size, strong, prefs.Scale)] = font = new Font(Typeface, size * prefs.Scale / 100, strong ? FontStyle.Bold : FontStyle.Regular);
        return font;
    }

    public Shell(Store store, string[] args, bool benchmark = false)
    {
        this.store = store;
        this.benchmark = benchmark;
        prefs = store.Load();
        machines = store.Machines();
        current = machines.Find(m => m.Id == prefs.Selected) ?? machines.FirstOrDefault();
        page = current == null ? "Setup" : "Home";
        Text = "ANDREMU   /   Android workspace   /   Alpha 0.6.0";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = KeyPreview = AllowDrop = true;
        MinimumSize = new Size(U(740), U(520));
        Size = new Size(Math.Min(U(1080), Screen.PrimaryScreen!.WorkingArea.Width), Math.Min(U(760), Screen.PrimaryScreen!.WorkingArea.Height));
        sidebar.Dock = DockStyle.Left;
        status.Dock = DockStyle.Bottom;
        bar.Dock = DockStyle.Top;
        body.Dock = DockStyle.Fill;
        Controls.AddRange([body, bar, status, sidebar]);
        status.Controls.AddRange([message, cancel]);
        cancel.Click += (_, _) => op?.Cancel();
        cancel.Visible = false;
        cancel.Text = "Cancel";
        cancel.FlatStyle = FlatStyle.Flat;
        cancel.FlatAppearance.BorderSize = 0;
        cancel.Cursor = Cursors.Hand;
        message.AutoEllipsis = true;
        message.TextAlign = ContentAlignment.MiddleLeft;
        message.Click += (_, _) => { if (message.Text.Length > 0) Readout("Activity", message.Text); };
        body.SizeChanged += (_, _) => Arrange();
        status.SizeChanged += (_, _) => LayoutFooter();
        bar.SizeChanged += (_, _) => { state.Left = bar.Width - state.Width - U(24); foreach (Button b in bar.Controls.OfType<Button>()) if (b.Text == "Ctrl + K") b.Visible = b.Right + U(6) < state.Left; };
        tick.Tick += (_, _) => RefreshLive();
        screens.Tick += (_, _) => WatchScreens();
        DragEnter += (_, e) => e.Effect = Online && !busy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] files) Run(() => Drop(files)); };
        DpiChanged += (_, _) => BeginInvoke(Rebuild);
        FormClosing += ClosingApp;
        Shown += async (_, _) =>
        {
            using (var process = Process.GetCurrentProcess())
                startup = (DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalMilliseconds;
            if (benchmark)
            {
                try
                {
                    using var proc = Process.GetCurrentProcess();
                    await Benchmark.Record(store.Root, proc, 15, "A - manager idle", default, startup);
                }
                catch (Exception ex) { File.WriteAllText(Path.Combine(store.Root, "error.txt"), ex.ToString()); Environment.ExitCode = 1; }
                Close();
            }
            else if (args.Length != 0) OpenRequest(args);
            else if (current != null && prefs.InstantResume) Run(() => Boot("quick"), true);

        };
        Rebuild();
        Say(store.Warnings.FirstOrDefault() ?? "Local workspace   ·   No telemetry");
    }
    void LayoutFooter()
    {
        cancel.SetBounds(status.Width - U(106), 0, U(96), status.Height);
        message.SetBounds(U(26), 0, status.Width - U(142), status.Height);
    }
    void Say(string text) => message.Text = text.Trim();
    void Palette()
    {

        bool dark = prefs.Theme == "Dark" || prefs.Theme == "System" &&
            Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1), 0);
        Color C(int light, int night) => Color.FromArgb(unchecked((int)0xff000000) | (dark ? night : light));
        paper = C(0xfafafa, 0x101010); ink = C(0x101010, 0xffffff);
        muted = C(0x555555, 0xbbbbbb); surface = C(0xffffff, 0x191919);
        line = C(0xdcdcdc, 0x383838); accent = C(0x000000, 0xffffff); tint = C(0xeeeeee, 0x242424);
        BackColor = body.BackColor = paper;
        status.BackColor = bar.BackColor = surface;
        sidebar.BackColor = Color.FromArgb(0, 0, 0);
        message.Font = Face(9); message.ForeColor = muted;
        cancel.ForeColor = accent; cancel.Font = Face(9, true);
        sidebar.Width = U(180); bar.Height = U(64); status.Height = U(38);
        LayoutFooter();
    }
    static void Clear(Control c)
    {
        while (c.Controls.Count > 0) c.Controls[0].Dispose();
    }
    void Rebuild()
    {
        Palette();
        Navigate(page);
    }
    void Navigate(string target)
    {
        page = target; displayed = State;
        SuspendLayout(); body.SuspendLayout(); sidebar.SuspendLayout(); bar.SuspendLayout();
        try
        {
            body.AutoScrollPosition = Point.Empty;
            rows.Clear(); live = null; prior = null;
            Clear(body); Clear(sidebar); bar.Controls.Remove(state); Clear(bar);
            BuildNav();
            if (page is not ("Setup" or "Studio")) Add(Txt(page, 21, true));
            switch (page)
            {
                case "Setup": SetupPage(); break;
                case "Settings": SettingsPage(); break;
                case "Diagnostics": DiagnosticsPage(); break;
                case "Home": HomePage(); break;
                case "Instances": InstancesPage(); break;
                case "Apps": AppsPage(); break;
                case "Studio": StudioPage(); break;
                case "Player": PlayerPage(); break;
                case "Snapshots": SnapshotsPage(); break;
                case "Performance": PerformancePage(); break;
            }
        }
        finally
        {
            sidebar.ResumeLayout(); bar.ResumeLayout(); body.ResumeLayout(); ResumeLayout();
            Arrange();
            tick.Enabled = sessions.Values.Any(s => s.Active) || page == "Performance";
        }
    }
    void BuildNav()
    {
        var brand = Txt("ANDREMU", 13, true, Color.White);
        brand.Location = new Point(U(50), U(21));
        sidebar.Controls.Add(brand);
        var mark = new PictureBox { Image = Icon?.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(U(14), U(18), U(30), U(30)) };
        mark.Disposed += (_, _) => mark.Image?.Dispose();
        sidebar.Controls.Add(mark);
        sidebar.AutoScroll = true;
        for (int i = 0; i < pages.Length; i++)
        {
            var name = pages[i];
            var nav = Btn(name, () => Navigate(name));
            nav.TextAlign = ContentAlignment.MiddleLeft;
            nav.Padding = new Padding(U(37), 0, 0, 0);
            nav.BackColor = name == page ? Color.FromArgb(255, 255, 255) : sidebar.BackColor;
            nav.ForeColor = name == page ? Color.FromArgb(0, 0, 0) : Color.FromArgb(220, 220, 220);
            nav.FlatAppearance.BorderSize = 0;
            nav.FlatAppearance.MouseOverBackColor = name == page ? Color.WhiteSmoke : Color.FromArgb(40, 40, 40);
            nav.SetBounds(U(9), U(75 + i * (prefs.Compact ? 35 : 42) + (i >= 6 ? 14 : 0)), U(160), U(prefs.Compact ? 34 : 40));
            var symbol = glyphs[i];
            nav.Paint += (_, e) =>
            {
                using var iconFont = new Font("Segoe MDL2 Assets", 11 * prefs.Scale / 100f);
                TextRenderer.DrawText(e.Graphics, symbol, iconFont, new Rectangle(U(8), 0, U(28), nav.Height), nav.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            };
            sidebar.Controls.Add(nav);
        }
        var pick = Choose(machines.Count == 0 ? ["No instances"] : machines.Select(m => m.Name).ToArray(), current?.Name, U(235));
        pick.AccessibleName = "Current instance";
        pick.SelectedIndex = current == null ? 0 : machines.IndexOf(current);
        pick.Enabled = machines.Count != 0;
        pick.Location = new Point(U(30), (bar.Height - pick.Height) / 2);
        pick.SelectionChangeCommitted += (_, _) => SelectDevice(machines[pick.SelectedIndex]);
        bar.Controls.Add(pick);
        var add = Btn("+  New", NewDevice);
        add.Location = new Point(pick.Right + U(12), (bar.Height - add.Height) / 2);
        bar.Controls.Add(add);
        var find = Btn("Ctrl + K", Commands);
        find.Location = new Point(add.Right + U(8), add.Top);
        bar.Controls.Add(find);
        void Fit() => find.Visible = find.Right + U(6) < bar.Width - U(185);
        Fit();

        state.TextAlign = ContentAlignment.MiddleRight;
        state.Font = Face(10, true); state.ForeColor = accent;
        state.SetBounds(bar.Width - U(185), 0, U(160), bar.Height);
        bar.Controls.Add(state);
        UpdateState();
    }
    void WatchScreens()
    {
        foreach (var session in sessions.Values) session.Watch(prefs.ScreenRest);
        // Look more often while a screen is off, so it is back as soon as the window opens.
        var pace = sessions.Values.Any(s => s.Resting) ? 300 : 1000;
        if (screens.Interval != pace) screens.Interval = pace;
        if (!busy && !sessions.Values.Any(s => s.Active)) screens.Stop();
    }
    void UpdateState() => state.Text = current == null ? "Setup required" : "●   " + State;

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            companion?.Dispose(); companion = null; tick.Dispose(); screens.Dispose();
            foreach (var player in players.Values) player.Dispose();
            foreach (var vm in sessions.Values) vm.Dispose();
            foreach (var f in fonts.Values) f.Dispose();
        }
        base.Dispose(disposing);
    }
}




