namespace Andremu;

internal sealed partial class Shell
{
    string image = Machine.SuggestImage(Host.Ram().Total);
    void Banner(string section, string heading)
    {
        var hero = new Panel { Height = U(98), BackColor = Color.FromArgb(17,17,19) };
        hero.Resize += (_,_) => hero.Invalidate();
        hero.Paint += (_,e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int w = hero.Width;
            g.SetClip(new Rectangle(U(300),0,Math.Max(0,w-U(300)),hero.Height));
            for(int i=0;i<64;i++)
            {
                using var pen = new Pen(Color.FromArgb(35 + i*2, Color.White), .85f);
                g.DrawBezier(pen,w-U(340),U(148+i),w-U(160),U(-145+i*3),w-U(112),U(244-i*4),w+U(30),U(-60+i));
            }
            g.ResetClip();
            g.DrawString(section,Face(9,true),Brushes.Silver,U(19),U(16));
            g.DrawString(heading,Face(19,true),Brushes.White,U(17),U(41));
        };
        Add(hero);
    }
    void SetupPage()
    {
        Banner("ANDROID    /    SETUP",current == null ? "Create your first device" : "Set up Android");
        var ram = Host.Ram();
        var recommended = Machine.Recommend(ram.Total);
        Strip(("Installed RAM", $"{ram.Total / 1024.0:N1} GiB"), ("Logical CPUs", Environment.ProcessorCount.ToString()),
            ("Hypervisor", Host.Hypervisor == true ? "Detected" : "Check setup"), ("Suggested", recommended));
        Section("01    Choose your Android SDK");
        Hint("Choose a trusted SDK folder or install the missing components here. Setup needs JDK 17+ and internet access for downloads.");
        var path = Input(prefs.SdkRoot, Math.Min(U(445), W - U(135)), "SDK location");
        void Apply(string dir)
        {
            if (sessions.Values.Any(s => s.Active)) throw new InvalidOperationException("Stop all devices before switching SDKs.");
            if (!Sdk.ValidRoot(dir))
                throw new IOException("Choose a local SDK directory without shell characters.");
            dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
            if (dir != prefs.SdkRoot && !Confirm($"Use Android tools from this folder? Only select an SDK you trust.\n\n{dir}")) return;
            prefs = prefs with { SdkRoot = dir };
            store.Save(prefs);
            Navigate("Setup");
        }
        Row(path, Btn("Browse", () =>
        {
            using var f = new FolderBrowserDialog { InitialDirectory = prefs.SdkRoot, Description = "Select trusted SDK root" };
            if (f.ShowDialog(this) == DialogResult.OK) Apply(f.SelectedPath);
        }), Btn("Apply", () => Apply(path.Text.Trim())));
        Section("02    Choose an Android version");
        var installed = Sdk.Images(prefs.SdkRoot);
        if (!installed.Contains(image) && installed.Length > 0 && !pickedImage) image = installed[0];
        var images = installed.Concat(new[] { "37.2", "37.0", "36", "35", "34", "33", "30" }.Select(i => $"system-images;android-{i};default;x86_64")).Distinct().ToArray();
        if (!images.Contains(image)) image = images[0];
        string VersionName(string api) => api.Split('.')[0] switch {
            "30"=>"Android 11   ", "31"=>"Android 12   ", "32"=>"Android 12L   ", "33"=>"Android 13   ",
            "34"=>"Android 14   ", "35"=>"Android 15   ", "36"=>"Android 16   ", "37"=>"Android 17   ", _=>"" };
        var titles = images.Select(id => $"{VersionName(id.Split(';')[1][8..])}API {id.Split(';')[1][8..]}   /   {id.Split(';')[2]}   /   x86_64   ·   {(installed.Contains(id) ? "Installed" : "Download")}").ToArray();
        var options = Choose(titles, titles[Array.IndexOf(images, image)], Math.Min(W,U(420)));
        options.AccessibleName = "Android image";
        options.SelectionChangeCommitted += (_, _) => { pickedImage = true; image = images[options.SelectedIndex]; Navigate("Setup"); };
        var issue = Sdk.Problem(prefs.SdkRoot, image);
        var progress = new Progress<string>(text => { if (!IsDisposed && busy) Say(text); });
        var install = Btn("Install Android SDK", () => Run(async () =>
        {
            await Sdk.InstallAsync(prefs.SdkRoot, image, progress, Token,
                terms => Task.FromResult(Readout("Android SDK agreement", terms, true)));
            Navigate("Setup");
            Say("SDK installation complete.");
        }, true), true);
        var verify = Btn("Verify files", () => Run(async () => Readout("File verification",
            await Sdk.VerifyAsync(prefs.SdkRoot, image, progress, Token)), true));
        Row(options, issue == null ? verify : install);
        var needs = new Machine { Image = image }.Tune(recommended).ExpectedRam;
        Hint($"This version uses about {needs:N0} MiB of memory while running." +
            (ram.Total < 12000 && needs >= 4096 ? " Android 13 suits this PC better." : ""));
        Hint(issue ?? "SDK tools and system image detected. Verify files to check for changes.");
        Section("03    Create a device");
        var create = Btn("Configure device", NewDevice, true, issue == null);
        Row(create, Btn("Run diagnostics", () => Navigate("Diagnostics")));
        path.TextChanged += (_, _) => { create.Enabled = verify.Enabled = install.Enabled = false; Say("Apply your SDK location to continue."); };
    }
    bool pickedImage;

    void NewDevice()
    {
        if (Sdk.Problem(prefs.SdkRoot, image) != null)
        {
            image = Sdk.Images(prefs.SdkRoot).FirstOrDefault() ?? image;
            if (Sdk.Problem(prefs.SdkRoot, image) is string issue) { Navigate("Setup"); Say(issue); return; }
        }
        Editor(new Machine { Image = image, Sensors = false, Name = "Android " + (machines.Count + 1) }.Tune(Machine.Recommend(Host.Ram().Total)), true);
    }
    void Editor(Machine m, bool create)
    {
        rows.Clear(); live = null; Clear(body); body.AutoScrollPosition = Point.Empty;
        Add(Txt(create ? "New instance" : "Device settings", 20, true));
        Hint($"API {m.Api}   /   {m.Image.Split(';')[2]}   /   x86_64    ·    {(create ? "Storage is private to this device." : "Hardware changes can invalidate saved snapshots.")}");
        var name = Input(m.Name, U(300), "Device name");
        var profile = Choose(Machine.Profiles, m.Profile, U(132));
        profile.AccessibleName = "Profile";
        Row(Txt("Name"), name, Txt("Profile"), profile);
        ComboBox? appearance = null;
        if (m.Api=="33")
        {
            appearance=Choose(["One UI 5–inspired","Minimal"],null,U(205));
            if (!create) appearance.SelectedIndex = m.Appearance switch { "Minimal" => 1, "Galaxy" => 0, _ => -1 };
            appearance.AccessibleName="Android 13 interface";
            Row(Txt("Android 13 interface"),appearance);
            if (!create) Hint("Changes apply on the next boot. Leave blank to keep your current settings.");
            Hint("One UI 5–inspired uses light mode, larger text, battery percentage and buttons. Minimal uses dark mode and gestures. Both keep the Android launcher.");
        }
        Section("CPU and memory");
        NumericUpDown Number(int min, int max, int value, int step, string label) => new()
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            Increment = step,
            Width = U(86),
            Font = Face(),
            ForeColor = ink,
            BackColor = surface,
            AccessibleName = label,
            Margin = new Padding(0, U(4), U(16), U(6))
        };
        var ram = Number(512, 8192, m.Ram, 128, "RAM MiB");
        var cores = Number(1, 8, m.Cores, 1, "CPU cores");
        var disk = Number(2, 64, m.DiskGb, 1, "Data partition GiB");
        disk.Enabled = create;
        Row(Txt("RAM (MiB)"), ram, Txt("vCPUs"), cores, Txt("Data (GiB)"), disk);
        Hint($"Below 1,536 MiB is experimental. This Android version uses at least {(m with { Ram = 512 }).ExpectedRam:N0} MiB, even when you choose less.");
        Section("Display and sound");
        var w = Number(320, 3840, m.Width, 20, "Width");
        var h = Number(320, 3840, m.Height, 20, "Height");
        var dpi = Number(120, 640, m.Dpi, 10, "Density");
        Row(Txt("Width"), w, Txt("Height"), h, Txt("DPI"), dpi, Btn("Swap", () => (w.Value, h.Value) = (h.Value, w.Value)));
        var gpu = Choose(["auto", "host", "software"], m.Gpu, U(132));
        gpu.AccessibleName = "Graphics renderer";
        var audio = Check("Audio output", m.Audio);
        var cpu = Check("Software CPU (slow)", m.SoftwareCpu);
        Row(Txt("Graphics"), gpu, audio, cpu);
        var sensors = Check("GPS and motion sensors", m.Sensors);
        var fast = Check("Fast start save (up to 4 GB)", m.FastStart);
        Row(sensors, fast);
        Hint("Turn sensors on for maps and games you tilt. Screen rotation always works. Without the fast start save, Android uses less disk but takes longer to start.");
        var dns = Input(m.Dns, U(200), "Automatic");
        Row(Txt("NAT network   /   DNS server"), dns);
        bool auto = false;
        foreach (var n in new[] { ram, cores, w, h, dpi }) n.ValueChanged += (_, _) => { if (!auto) profile.SelectedItem = "Custom"; };
        profile.SelectionChangeCommitted += (_, _) =>
        {
            if (profile.Text == "Custom") return;
            auto = true;
            var spec = m.Tune(profile.Text);
            ram.Value = spec.Ram; cores.Value = spec.Cores; w.Value = spec.Width; h.Value = spec.Height; dpi.Value = spec.Dpi;
            auto = false;
        };
        async Task SaveDevice(bool boot)
        {
            var next = m with
            {
                Appearance = appearance == null || appearance.SelectedIndex < 0 ? m.Appearance : appearance.SelectedIndex==0 ? "Galaxy" : "Minimal",
                Name = name.Text.Trim(),
                Profile = profile.Text,
                Ram = (int)ram.Value,
                Cores = (int)cores.Value,
                Width = (int)w.Value,
                Height = (int)h.Value,
                Dpi = (int)dpi.Value,
                Gpu = gpu.Text,
                Audio = audio.Checked,
                SoftwareCpu = cpu.Checked,
                Sensors = sensors.Checked,
                FastStart = fast.Checked,
                Dns = dns.Text.Trim(),
                DiskGb = (int)disk.Value
            };
            next.Validate();
            if (machines.Any(d => d.Id != next.Id && d.Name.Equals(next.Name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("Choose a unique name.");
            if (create) await store.CreateAsync(prefs.SdkRoot, next, Token);
            else store.Update(next);
            SelectDevice(next, "Home");
            if (boot) await Boot("quick");
        }
        Row(Btn(create ? "Create and start" : "Save and start", () => Run(() => SaveDevice(true), true), true),
            Work(create ? "Create only" : "Save", () => SaveDevice(false)), Btn("Cancel", () => Navigate(page)));
        Arrange();
        name.Focus();
    }
    void SelectDevice(Machine m, string? target = null)
    {
        current = m;
        machines = store.Machines();
        prefs = prefs with { Selected = m.Id };
        store.Save(prefs);
        packages = []; snapshots = [];
        Navigate(target ?? page);
    }
    void InstancesPage()
    {
        Hint("Select a device below. Switch active sessions from the menu at the top.");
        Row(Btn("+  New instance", NewDevice, true), Btn("Import archive", () => Run(() => Import(null), true)));
        foreach (var device in machines)
        {
            var vm = sessions.GetValueOrDefault(device.Id);
            Section(device.Name);
            Hint($"{vm?.State ?? "Stopped"}   ·   API {device.Api}   ·   {device.Profile}   ·   about {device.ExpectedRam:N0} MiB   ·   {device.Cores} vCPU   ·   {device.Width} × {device.Height}");
            bool off = vm?.Active != true;
            Row(Btn("Open", () => SelectDevice(device, "Home"), true), Btn("Edit", () => Editor(device, false), false, off),
                Work("Disk use", async () =>
                {
                    var size = await Task.Run(() => Host.Usage(store.Folder(device)));
                    Readout(device.Name, $"Configured data partition   {device.DiskGb} GiB\nLogical file size   {size.Logical / 1048576.0:N1} MiB\nOn disk   {size.Physical / 1048576.0:N1} MiB\n\nShared SDK image excluded.");
                }), Work("Clear save", async () =>
                {
                    if (!Confirm($"Clear the fast start save of {device.Name}?\n\nYour apps, files and named snapshots stay. The next start takes longer and creates a new save.")) return;
                    var freed = await Task.Run(() => store.ClearSave(device));
                    Say(freed == 0 ? "There is no fast start save to clear." : $"Freed {freed / 1048576.0:N0} MiB. Apps and files were kept.");
                }, false, off), Btn("Clone", () => Run(() => Import(device), true), false, off),
                Btn("Export", () => Run(async () =>
                {
                    using var file = new SaveFileDialog { Filter = "ANDREMU backup|*.andremu", FileName = device.Id + ".andremu" };
                    if (file.ShowDialog(this) == DialogResult.OK) await Task.Run(() => store.ExportAsync(prefs.SdkRoot, device, file.FileName, Token));
                }, true), false, off),
                Work("Delete", async () =>
                {
                    if (!Confirm($"Permanently delete {device.Name}, its apps, local data and snapshots?")) return;
                    await RemoveDevice(device);
                }, false, off));
        }
    }
    async Task RemoveDevice(Machine device)
    {
        await Task.Run(() => store.Delete(device));
        sessions.Remove(device.Id, out var old); old?.Dispose();
        machines = store.Machines();
        if (current == device) current = machines.FirstOrDefault();
        prefs.Pins.Remove(device.Id);
        prefs.Recent.Remove(device.Id);
        prefs = prefs with { Selected = current?.Id };
        store.Save(prefs); packages = []; snapshots = [];
        Navigate("Instances");
    }
    async Task Import(Machine? source)
    {
        string path = Path.Combine(store.Root, Machine.NewId() + ".andremu");
        if (source == null)
        {
            using var f = new OpenFileDialog { Filter = "ANDREMU backup|*.andremu" };
            if (f.ShowDialog(this) != DialogResult.OK || !Confirm("Only restore backups you trust. Checksums cannot establish who created an archive. Continue?")) return;
            path = f.FileName;
        }
        try
        {
            if (source != null) await Task.Run(() => store.ExportAsync(prefs.SdkRoot, source, path, Token));
            var copy = await Task.Run(() => store.ImportAsync(prefs.SdkRoot, path, Token));
            SelectDevice(copy, "Home");
        }
        finally { if (source != null) File.Delete(path); }
    }
}


