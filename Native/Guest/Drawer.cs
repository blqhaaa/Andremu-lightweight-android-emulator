namespace Andremu;

/// <summary>One desktop entry per Android package advertising a launcher activity.</summary>
internal sealed class Drawer : Form
{
    readonly FlowLayoutPanel grid = new()
    {
        Dock = DockStyle.Fill, AutoScroll = true, Padding = new(0, 8, 0, 8)
    };
    readonly TextBox search = new() { Dock = DockStyle.Fill, PlaceholderText = "Search package names", AccessibleName = "Search apps" };
    readonly Label count = new() { Dock = DockStyle.Bottom, Height = 32, TextAlign = ContentAlignment.MiddleLeft };
    readonly Button android = new() { Text = "Android drawer", Dock = DockStyle.Right, Width = 152, Visible = false };
    readonly Dictionary<string, Button> tiles = new();
    readonly ToolTip tips = new();
    readonly CancellationTokenSource lifetime = new();
    readonly Session session;
    string? selected;
    bool openAndroid;
    bool disposed;

    public static async Task ShowAsync(IWin32Window owner, Session session, Func<string, Task> launch, bool dark)
    {
        var result = await session.AdbAsync("shell", "cmd", "package", "query-activities", "--components",
            "--user", "current", "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER");
        var apps = Packages(result);
        using var form = new Drawer(session, apps, dark);
        if (form.ShowDialog(owner) != DialogResult.OK) return;
        if (form.openAndroid)
        {
            string response = await session.AdbAsync("shell", "am", "start", "-W", "-a", "android.intent.action.ALL_APPS");
            if (!Guest.Lines(response).Any(line => line == "Status: ok"))
                throw new InvalidOperationException("The selected Android launcher did not open its app drawer.");
        }
        else if (form.selected is { } package) await launch(package);
    }

    internal static string[] Packages(string output)
    {
        var lines = Guest.Lines(output);
        var packages = lines.Where(s => s.IndexOf('/') > 0 && !s.EndsWith('/'))
            .Select(s => s[..s.IndexOf('/')]).Where(Guest.IsPackage)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (packages.Length == 0 && lines.Length > 0 && !lines.Any(s => s.StartsWith("No activities found")))
            throw new InvalidDataException("This Android image did not return a launcher activity list.");
        return packages;
    }

    Drawer(Session session, string[] packages, bool dark)
    {
        this.session = session;
        Text = "ANDREMU   /   Apps";
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(420, 360);
        ClientSize = new Size(820, 560);
        Padding = new Padding(18);
        BackColor = dark ? Color.FromArgb(15, 15, 15) : Color.White;
        ForeColor = dark ? Color.White : Color.Black;
        search.BackColor = dark ? Color.FromArgb(30, 30, 30) : Color.White;
        search.ForeColor = ForeColor;
        search.BorderStyle = BorderStyle.FixedSingle;
        android.FlatStyle = FlatStyle.Flat;
        android.Click += (_, _) => { openAndroid = true; DialogResult = DialogResult.OK; };
        var top = new Panel { Dock = DockStyle.Top, Height = 32 };
        top.Controls.AddRange([search, android]);
        Controls.AddRange([grid, top, count]);
        grid.SuspendLayout();
        try
        {
            foreach (string package in packages)
            {
                var button = new Button
                {
                    AccessibleName = package, Text = package, AutoEllipsis = true, UseMnemonic = false,
                    TextImageRelation = TextImageRelation.ImageAboveText, FlatStyle = FlatStyle.Flat,
                    Width = 180, Height = 108, Margin = new(4), Padding = new(5),
                    BackColor = dark ? Color.FromArgb(26, 26, 26) : Color.FromArgb(249, 249, 249),
                    ForeColor = ForeColor, Cursor = Cursors.Hand
                };
                button.FlatAppearance.BorderColor = dark ? Color.FromArgb(54, 54, 54) : Color.Gainsboro;
                button.Click += (_, _) => { selected = package; DialogResult = DialogResult.OK; };
                tiles.Add(package, button);
                tips.SetToolTip(button, package);
                grid.Controls.Add(button);
            }
        }
        finally { grid.ResumeLayout(); }
        search.TextChanged += (_, _) => Filter();
        search.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            tiles.Values.FirstOrDefault(b => b.Visible)?.PerformClick();
        };
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        FormClosed += (_, _) => lifetime.Cancel();
        Shown += async (_, _) =>
        {
            search.Focus();
            Filter();
            await LoadArtworkAsync(lifetime.Token);
        };
    }

    void Filter()
    {
        grid.SuspendLayout();
        int matches = 0;
        foreach (var (package, button) in tiles)
        {
            bool show = package.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase);
            button.Visible = show;
            if (show) matches++;
        }
        grid.AutoScrollPosition = Point.Empty;
        grid.ResumeLayout();
        count.Text = $"{matches} of {tiles.Count} launcher packages     ·     Enter to open     ·     Esc to close";
    }

    async Task LoadArtworkAsync(CancellationToken token)
    {
        try
        {
            var handler = await session.AdbAsync(token, "shell", "cmd", "package", "resolve-activity",
                "--brief", "-a", "android.intent.action.ALL_APPS");
            if (!token.IsCancellationRequested)
                android.Visible = Guest.Lines(handler).Any(s => s.IndexOf('/') > 0 && Guest.IsPackage(s[..s.IndexOf('/')]));
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or TimeoutException)
        { /* Optional launcher action. The package grid still works independently. */ }

        foreach (var (package, button) in tiles.Take(64))
        {
            if (token.IsCancellationRequested || !session.Ready) break;
            try
            {
                var data = await session.AdbAsync(token, "shell", DrawerIcon.Script(package));
                if (token.IsCancellationRequested) break;
                if (data.Trim() == "UNAVAILABLE") break;
                button.Image = DrawerIcon.Decode(data, LogicalToDeviceUnits(42));
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or TimeoutException)
            { break; }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            lifetime.Cancel();
            lifetime.Dispose();
            tips.Dispose();
            foreach (var button in tiles.Values) button.Image?.Dispose();
            Font.Dispose();
        }
        base.Dispose(disposing);
    }
}
