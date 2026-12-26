namespace Andremu;

internal sealed partial class Shell
{
    string[] Pins => current == null ? [] : prefs.Pins.GetValueOrDefault(current.Id) ?? [];

    void TogglePin(string id)
    {
        if (current == null || !Guest.IsPackage(id)) return;
        var pins = Pins.Contains(id) ? Pins.Where(x => x != id).ToArray() : Pins.Append(id).ToArray();
        if (pins.Length > 8) { Say("Unpin an app first. Each device has eight slots."); return; }
        var copy = new Dictionary<string, string[]>(prefs.Pins) { [current.Id] = pins };
        var next = prefs with { Pins = copy };
        store.Save(next);
        prefs = next;
        Navigate(page);
        Say(pins.Contains(id) ? "Pinned to Home and Ctrl + K." : "Removed from Home.");
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != (Keys.Control | Keys.K)) return base.ProcessCmdKey(ref msg, keyData);
        if (!busy) Commands();
        return true;
    }

    internal static bool Matches(string label, string query) =>
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            label.Contains(word, StringComparison.OrdinalIgnoreCase));

    void Commands()
    {
        if (busy) return;
        var actions = new List<(string Label, Action Run)>();
        foreach (var target in pages) actions.Add(("Open    " + target, () => Navigate(target)));
        foreach (var device in machines) actions.Add(("Switch device    " + device.Name, () => SelectDevice(device)));
        foreach (var pkg in Pins.Concat(Recents).Where(Guest.IsPackage).Distinct())
            actions.Add(("Launch    " + pkg, () => Run(() => Launch(pkg), true)));
        if (current != null && !Active) actions.Add(("Start or resume Android", () => Run(() => Boot("quick"), true)));
        if (Online)
        {
            actions.Add(("Copy screenshot to clipboard", () => Run(CopyFrame)));
            actions.Add(("Open app drawer", () => Run(ShowDrawer)));
            actions.Add(("Install APK", () => Run(Install)));
            actions.Add(("Toggle fullscreen", () => Player().ToggleFullscreen()));
            actions.Add(("Toggle FPS overlay", () => Player().ToggleOverlay()));
        }
        using var dialog = new Form { Text = "Quick actions", BackColor = paper, ForeColor = ink,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(U(495),U(352)), Padding = new Padding(U(16)) };
        var query = Input("", U(450), "Find a command, device or app");
        query.Dock = DockStyle.Top;
        query.PlaceholderText = "Find a command, device or app";
        var list = new ListBox { Dock = DockStyle.Fill, BackColor = surface, ForeColor = ink,
            BorderStyle = BorderStyle.None, Font = Face(12), AccessibleName = "Matching actions" };
        dialog.Controls.Add(list);
        dialog.Controls.Add(query);
        var matches = actions;
        void Filter()
        {
            matches = actions.Where(a => Matches(a.Label,query.Text)).ToList();
            list.Items.Clear();
            list.Items.AddRange(matches.Select(a => a.Label).ToArray());
            if (matches.Count > 0) list.SelectedIndex = 0;
        }
        query.TextChanged += (_,_) => Filter();
        Filter();
        dialog.ActiveControl = query;
        dialog.KeyPreview = true;
        dialog.KeyDown += (_,e) =>
        {
            if (e.KeyCode == Keys.Escape) dialog.DialogResult = DialogResult.Cancel;
            else if (e.KeyCode == Keys.Enter && list.SelectedIndex >= 0) dialog.DialogResult = DialogResult.OK;
            else if (e.KeyCode is Keys.Up or Keys.Down && matches.Count > 0)
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.KeyCode == Keys.Up ? -1 : 1),0,matches.Count-1);
            else return;
            e.SuppressKeyPress = true;
        };
        list.MouseDoubleClick += (_,e) => { if (list.IndexFromPoint(e.Location) >= 0) dialog.DialogResult = DialogResult.OK; };
        if (dialog.ShowDialog(this) == DialogResult.OK && list.SelectedIndex >= 0)
            try { matches[list.SelectedIndex].Run(); } catch(Exception ex) { Fail(ex); }
    }
}
