namespace Andremu;



internal sealed partial class Shell
{
    Label Txt(string text, float size = 10, bool strong = false, Color? color = null) => new()
    {
        Text = text,
        AutoSize = true,
        Font = Face(size, strong),
        ForeColor = color ?? ink,
        UseMnemonic = false,
        Margin = new Padding(0, U(6), U(10), U(4)),
        BackColor = Color.Transparent
    };
    Button Btn(string name, Action click, bool primary = false, bool enabled = true)
    {
        Button b = new()
        {
            Text = name,
            AutoSize = false,
            Height = U(34),
            Font = Face(10, true),
            Width = TextRenderer.MeasureText(name, Face(10, true)).Width + U(28),
            BackColor = primary && enabled ? accent : surface,
            ForeColor = primary && enabled ? paper : ink,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            Enabled = enabled,
            Margin = new Padding(0, 0, U(8), U(6)),
            UseMnemonic = false
        };
        b.FlatAppearance.BorderColor = primary && enabled ? accent : line;
        b.Paint += (_,e) =>
        {
            if (b.Enabled || b.TextAlign != ContentAlignment.MiddleCenter || SystemInformation.HighContrast) return;
            var bounds = Rectangle.Inflate(b.ClientRectangle, -1, -1);
            using var brush = new SolidBrush(tint);
            e.Graphics.FillRectangle(brush,bounds);
            TextRenderer.DrawText(e.Graphics,b.Text,b.Font,bounds,muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        };
        b.Click += (_, _) =>
        {
            try { click(); }
            catch (Exception ex) { Fail(ex); }
        };
        return b;
    }
    Button Work(string name, Func<Task> click, bool primary = false, bool enabled = true) =>
        Btn(name, () => Run(click), primary, enabled);
    ComboBox Choose(string[] options, string? value, int width)
    {
        var c = new ComboBox
        {
            Width = width,
            BackColor = surface,
            ForeColor = ink,
            Font = Face(),
            FlatStyle = FlatStyle.Flat,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(0, U(3), U(10), U(5))
        };
        c.Items.AddRange(options);
        c.SelectedIndex = Math.Max(0, Array.IndexOf(options, value));
        return c;
    }
    TextBox Input(string value, int width, string label) => new()
    {
        Text = value,
        BackColor = surface,
        ForeColor = ink,
        Width = width,
        Font = Face(),
        BorderStyle = BorderStyle.FixedSingle,
        AccessibleName = label,
        PlaceholderText = label,
        Margin = new Padding(0, U(4), U(10), U(5))
    };
    CheckBox Check(string text, bool value) => new()
    {
        Text = text,
        Checked = value,
        ForeColor = ink,
        Font = Face(),
        AutoSize = true,
        Margin = new Padding(0, U(5), U(20), U(5))
    };
    void Add(Control c)
    {
        rows.Add(c); body.Controls.Add(c);
    }
    void Section(string title)
    {
        Add(new Panel { BackColor = line, Height = 1 });
        Add(Txt(title, 12, true));
    }
    void Hint(string text) => Add(Txt(text, 10, false, muted));
    FlowLayoutPanel Row(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { WrapContents = true, Width = W, Margin = Padding.Empty };
        panel.Controls.AddRange(controls);
        Add(panel);
        return panel;
    }
    void Strip(params (string name, string value)[] data)
    {
        var row = Row();
        row.BackColor = tint;
        row.Padding = new Padding(U(14), U(10), U(4), U(10));
        foreach (var (name, value) in data)
        {
            var c = new Panel { Width = U(145), Height = U(56), Margin = Padding.Empty };
            var title = Txt(name, 9, false, muted);
            var stat = Txt(value, 12, true, accent);
            stat.Location = new Point(0, U(23));
            c.Controls.AddRange([title, stat]);
            row.Controls.Add(c);
        }
    }
    bool arranging;
    void Arrange()
    {
        if (arranging || rows.Count == 0) return;
        arranging = true;
        try
        {
            int y = U(20);
            var scroll = body.AutoScrollPosition;
            foreach (var c in rows)
            {
                if (c is Label label)
                {
                    label.MaximumSize = new Size(W, 0);
                    label.Size = label.GetPreferredSize(new Size(W, 0));
                }
                else
                {
                    c.Width = W;
                    if (c is FlowLayoutPanel row)
                    {
                        row.PerformLayout();
                        c.Height = row.Controls.Cast<Control>().Select(t => t.Bottom + t.Margin.Bottom).DefaultIfEmpty(0).Max() + row.Padding.Bottom;
                    }
                }
                c.Location = new Point(U(30) + scroll.X, y + scroll.Y);
                y += c.Height + Gap;
            }
            body.AutoScrollMinSize = new Size(0, y + U(30));
        }
        finally { arranging = false; }
    }
    bool Confirm(string question) => MessageBox.Show(this, question, "ANDREMU", MessageBoxButtons.YesNo,
        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    bool Readout(string title, string text, bool consent = false)
    {
        using var form = new Form
        {
            Text = title,
            BackColor = paper,
            StartPosition = FormStartPosition.CenterParent,
            Size = new Size(U(660), U(490)),
            MinimizeBox = false,
            Padding = new Padding(U(16)),
            ShowInTaskbar = false
        };
        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            Font = Face(),
            ForeColor = ink,
            BackColor = surface,
            Text = text.ReplaceLineEndings(),
            BorderStyle = BorderStyle.FixedSingle
        };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = U(47), Padding = new Padding(0, U(10), 0, 0) };
        var close = Btn(consent ? "Decline" : "Close", () => form.DialogResult = DialogResult.Cancel);
        form.CancelButton = close;
        actions.Controls.Add(close);
        if (consent)
        {
            actions.Controls.Add(Btn("I agree", () => form.DialogResult = DialogResult.OK, true));
            actions.Controls.Add(Btn("Read SDK terms", () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://developer.android.com/studio/terms") { UseShellExecute = true })));
        }
        form.Controls.AddRange([box, actions]);
        return form.ShowDialog(this) == DialogResult.OK;
    }
    CancellationToken Token => op!.Token;
    internal bool ThrowOnFailure { get; set; }
    void Fail(Exception ex)
    {
        Say(ex.Message);
        if (ThrowOnFailure) throw new Exception("UI failed", ex); if (!closing) Readout("Action unsuccessful", ex.Message);
    }
    async void Run(Func<Task> work, bool allowCancel = false)
    {
        if (busy) { Say("Wait for the current operation to finish."); return; }
        busy = true;
        bar.Enabled = sidebar.Enabled = body.Enabled = false;
        op = new();
        cancel.Visible = allowCancel;
        Say("Working…");
        try
        {
            await work();
            if (message.Text == "Working…") Say("Done");
        }
        catch (OperationCanceledException) { Say("Operation cancelled. Check Diagnostics for device state."); }
        catch (Exception ex) { Fail(ex); }
        finally
        {
            busy = false;
            op.Dispose(); op = null;
            cancel.Visible = false;
            bar.Enabled = sidebar.Enabled = body.Enabled = true;
            UpdateState();
            tick.Enabled = sessions.Values.Any(s => s.Active) || page == "Performance";
        }
    }

}
