using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Andremu;

internal sealed partial class Shell
{
    string[] snapshots = [], packages = [];
    string[] Recents => current == null ? [] : prefs.Recent.GetValueOrDefault(current.Id) ?? [];
    public void OpenRequest(string[] args)
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (args is ["--companion", { Length: 32 } token] && token.All(char.IsAsciiHexDigit))
        {
            companion?.Dispose();
            companion = new ApiServer();
            companion.Start(this, token);
            return;
        }
        if (args.Length == 0) return;
        Run(async () =>
        {
            if (args is not ["--launch", var id, var pkg] || !Machine.ValidId(id) || !Guest.IsPackage(pkg))
                throw new ArgumentException("Expected --launch <instance ID> <package ID>.");
            var device = machines.Find(x => x.Id == id) ?? throw new IOException("Shortcut refers to a removed device.");
            SelectDevice(device, "Home");
            await Launch(pkg);
            WindowState = FormWindowState.Minimized;
        }, true);
    }
    void ClosingApp(object? sender, FormClosingEventArgs e)
    {
        if (closing || e.CloseReason == CloseReason.WindowsShutDown) return;
        if (busy) { e.Cancel = true; Say("Wait for the current operation or cancel it first."); return; }
        var active = sessions.Values.Where(vm => vm.Active).ToList();
        if (active.Count == 0) return;
        e.Cancel = true;
        if (!Confirm($"Stop {active.Count} active Android session(s) and exit? Save your work first.")) return;
        Run(async () =>
        {
            await StopWithProgress(active,false,false);
            closing = true;
            BeginInvoke(Close);
        });
    }
    async Task Boot(string mode)
    {
        var device = current ?? throw new InvalidOperationException("Choose a device.");
        if (Active)
        {
            if (Vm!.Paused) await Vm.PauseAsync(false);
            if (!Online) throw new InvalidOperationException("Android is not ready. Inspect the emulator window or stop this session.");
            return;
        }
        if (players.Remove(device.Id, out var oldPlayer)) oldPlayer.Dispose();
        if (sessions.Remove(device.Id, out var previous)) previous.Dispose();
        var session = new Session(prefs.SdkRoot, store.Home, device);
        sessions[device.Id] = session;
        governors[device.Id] = new();
        try
        {
            tick.Start(); screens.Start();
            Say("Waiting for Android to report boot completion…");
            if (mode == "quick" && await session.TryReconnectAsync(Token))
            {
                if (session.Paused) await session.PauseAsync(false);
                await ProbeInput("Reconnected to Android.");
                return;
            }
            if (!Sdk.Images(prefs.SdkRoot).Contains(device.Image)) throw new IOException("The configured Android image is missing. Open Setup to install " + device.Image);
            var free = Host.Ram().Free;
            if (free < 450 || free < Math.Max(device.Ram, 1536) / 2)
                throw new InvalidOperationException($"Only {free} MiB available. Close other apps or reduce guest memory.");
            if (free < device.ExpectedRam + 512 && !Confirm($"Android may use up to {device.ExpectedRam} MiB with only {free} MiB available. This may cause paging. Continue?")) throw new OperationCanceledException();
            Store.CheckSpace(store.Home, 1L << 30);
            store.Update(device);
            await session.StartAsync(mode, Token); RecordEvent(mode + "-boot", session.BootTime!.Value);
            if(mode != "safe" && device.Appearance.Length>0)
            {
                var marker=Path.Combine(store.Folder(device),"appearance.applied");
                if(AppearancePreset.Pending(marker, device.Appearance))
                {
                    try
                    {
                        await AppearancePreset.Apply(device.Appearance,session.AdbAsync);
                        Store.Write(marker,device.Appearance);
                    }
                    catch(Exception ex)
                    {
                        Say("Android started. Preset incomplete, retry on next boot. "+ex.Message);
                        return;
                    }
                }
            }
            await ProbeInput($"Android booted after {session.BootTime?.TotalSeconds:N2} seconds.");
        }
        finally { Navigate("Home"); }
    }
    void RecordEvent(string action, TimeSpan duration)
    {
        var dir = Path.Combine(store.Root, "benchmarks");
        Directory.CreateDirectory(dir);
        var evt = new
        {
            utc = DateTime.UtcNow,
            version = Application.ProductVersion,
            action,
            elapsedMs = duration.TotalMilliseconds,
            profile = current?.Profile,
            image = current?.Image
        };
        File.AppendAllText(Path.Combine(dir, "events.jsonl"), JsonSerializer.Serialize(evt) + Environment.NewLine);
    }
    async Task StopWithProgress(IReadOnlyList<Session> active, bool force, bool power)
    {
        var clock=Stopwatch.StartNew();
        foreach (var pair in sessions.Where(p => active.Contains(p.Value)))
            if (players.Remove(pair.Key, out var view)) view.Dispose();
        var tasks=active.Select(vm=>power ? vm.PowerOffAsync() : vm.StopAsync(force)).ToArray();
        var all=Task.WhenAll(tasks);
        using var timer=new System.Windows.Forms.Timer {Interval=1000};
        void Report() => Say($"Stopping Android   ·   {tasks.Count(t=>t.IsCompletedSuccessfully)} of {tasks.Length} stopped   ·   {clock.Elapsed.TotalSeconds:F0}s elapsed");
        timer.Tick+=(_,_)=>Report();
        Report();
        timer.Start();
        await all;
        timer.Stop();
        Say($"Android stopped in {clock.Elapsed.TotalSeconds:N1}s.");
    }
    async Task Stop(bool force = false, bool power = false)
    {
        if (force && !Confirm("Force stop this emulator? Unsaved data may be lost and virtual disks can be damaged.")) return;
        var clock = Stopwatch.StartNew();
        try
        {
            await StopWithProgress([Vm!],force,power);
            RecordEvent(power ? "power-off" : force ? "force-stop" : "stop", clock.Elapsed);
            packages = []; snapshots = [];
        }
        finally { Navigate("Home"); }
    }
    void HomePage()
    {
        if (current == null)
        {
            Hint("Set up the Android SDK and create a device to start your first session.");
            Row(Btn("Open setup", () => Navigate("Setup"), true));
            return;
        }
        Section(current.Name);
        Strip(("Android", $"API {current.Api}"), ("Profile", current.Profile), ("Memory", $"About {current.ExpectedRam:N0} MiB"), ("Display", $"{current.Width} × {current.Height}"));
        if (!Active)
        {
            bool saved = File.Exists(Path.Combine(store.Home, current.Id+".running")) ||
                File.Exists(Path.Combine(store.Folder(current),"snapshots","default_boot","snapshot.pb"));
            Row(Btn(saved ? "Instant resume" : "Start", () => Run(() => Boot("quick"), true), true), Btn("Cold boot", () => Run(() => Boot("cold"), true)),
                Btn("Safe boot", () => Run(() => Boot("safe"), true)), Btn("Configure", () => Editor(current, false)));
            Hint("Start uses Quick Boot or reconnects a running device. If Android freezes, choose Safe boot. It skips saved state and preset changes, uses software graphics and disables Vulkan and audio.");
        }
        else
        {
            Row(Work(Vm!.Paused ? "Resume" : "Pause", async () => { await Vm.PauseAsync(!Vm.Paused); Navigate(page); }, true, Online || Vm.Paused),
                Work("Stop", () => Stop()), Work("Power off", () => Stop(power: true), false, Online), Work("Force stop", () => Stop(true)));
            Row(Work("Wake screen", () => Android.KeyAsync(224), false, Online),
                Work("Direct control", DirectControl, false, Online),
                Btn("Restart in Safe boot", () => Run(RestartSafe,true)));
            if (!string.IsNullOrEmpty(Vm.InputNote)) Hint(Vm.InputNote);
            Hint($"{Vm.Serial}   ·   {Vm.Graphics} graphics   ·   {Vm.State}");
        }
        Section("Applications");
        Row(Work("Install APK", Install, true, Online), Btn("App library", () => Navigate("Apps"), false, Online),
            Btn("Player controls", () => Navigate("Player"), false, Online), Btn("Snapshots", () => Navigate("Snapshots"), false, Online));
        if (Pins.Length > 0)
        {
            Section("Pinned apps");
            foreach (var pkg in Pins) Row(Work("Launch", () => Launch(pkg)), Btn("Unpin", () => TogglePin(pkg)), Txt(pkg));
        }
        if (Recents.Length > 0)
        {
            Section("Recently launched");
            foreach (var pkg in Recents.Where(Guest.IsPackage).Take(5)) Row(Work("Launch", () => Launch(pkg)), Txt(pkg));
        }
        else Hint(Online ? "Drop an APK here, or pin an installed app from Apps." : "Start Android, then drop an APK here or choose Install APK.");
    }
    bool NeedsDevice()
    {
        if (Online) return false;
        Hint("This view needs a running Android device.");
        Row(Btn(current == null ? "Set up Android" : "Go to Home", () => Navigate(current == null ? "Setup" : "Home"), true));
        return true;
    }
    void SnapshotsPage()
    {
        if (NeedsDevice()) return;
        Hint("Snapshots include device state and app data. Keep separate backups before changing hardware or SDK versions.");
        var name = Input("", U(230), "Snapshot name");
        async Task Do(string action, string key)
        {
            if (action == "load" && !Confirm($"Restore {key}? Changes since the snapshot will be lost.")) return;
            if (action == "delete" && !Confirm($"Delete snapshot {key}?")) return;
            var clock = Stopwatch.StartNew();
            await Vm!.SnapshotAsync(action, key);
            RecordEvent("snapshot-" + action, clock.Elapsed);
            packages = [];
            await List();
        }
        async Task List() { snapshots = await Vm!.SnapshotsAsync(); Navigate(page); Say($"{snapshots.Length} named snapshots found."); }
        Row(name, Work("Save", () => Do("save", name.Text.Trim()), true), Work("Refresh list", List));
        foreach (var entry in snapshots) Row(Work("Restore", () => Do("load", entry)), Work("Delete", () => Do("delete", entry)), Txt(entry));
    }
    async Task Drop(string[] files)
    {
        if (files.Length == 0) return;
        if (files.All(f => Path.GetExtension(f).Equals(".apk", StringComparison.OrdinalIgnoreCase)))
        {
            if (!Confirm($"Install {files.Length} APK file(s) as one app on {current!.Name}? Only install trusted software.")) return;
            await Android.InstallAsync(files);
            await LoadApps();
            Say("Android package manager confirmed installation.");
        }
        else
        {
            if (!Confirm($"Copy {files.Length} file(s) to Android Downloads?")) return;
            foreach (var file in files) Say(await Android.PushAsync(file));
        }
    }
    async Task Install()
    {
        using var select = new OpenFileDialog { Multiselect = true, Filter = "APK or split APK set|*.apk" };
        if (select.ShowDialog(this) == DialogResult.OK) await Drop(select.FileNames);
    }
    async Task Launch(string pkg)
    {
        await Boot("quick");
        var watch = Stopwatch.StartNew();
        await Android.LaunchAsync(pkg);
        var elapsed = watch.Elapsed;
        prefs.Recent[current!.Id] = new[] { pkg }.Concat(Recents).Distinct().Take(5).ToArray();
        store.Save(prefs);
        RecordEvent("app-launch", elapsed);
        Say($"Android launched {pkg} in {elapsed.TotalMilliseconds:N0} ms including ADB.");
    }
    void Shortcut(string pkg, bool menu)
    {
        if (!Guest.IsPackage(pkg)) throw new InvalidDataException();
        var folder = Environment.GetFolderPath(menu ? Environment.SpecialFolder.Programs : Environment.SpecialFolder.DesktopDirectory);
        var path = Path.Combine(folder, $"Android - {pkg[..Math.Min(pkg.Length, 75)]} - {current!.Id[3..9]}.lnk");
        if (File.Exists(path) && !Confirm("Replace this existing shortcut?")) return;
        dynamic linkService = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        dynamic link = linkService.CreateShortcut(path);
        try
        {
            link.TargetPath = Application.ExecutablePath;
            link.Arguments = $"--launch {current.Id} {pkg}";
            link.Description = pkg + " on " + current.Name;
            link.Save();
        }
        finally { Marshal.ReleaseComObject(link); Marshal.ReleaseComObject(linkService); }
        Say("Shortcut created in " + folder);
    }
    bool includeSystem;
    async Task LoadApps()
    {
        packages = await Android.PackagesAsync(includeSystem);
        Navigate("Apps"); Say($"{packages.Length} packages found.");
    }
    async Task FrameTimings(string pkg)
    {
        if (!Guest.IsPackage(pkg)) throw new InvalidDataException("Invalid package.");
        var response = await Vm!.AdbAsync("shell", "dumpsys", "gfxinfo", pkg, "framestats");
        var result = FrameReport.Parse(response);
        var dir = Directory.CreateDirectory(Path.Combine(store.Root, "benchmarks"));
        var file = Path.Combine(dir.FullName, $"frames-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.json");
        Store.Write(file, JsonSerializer.Serialize(result, Store.Json));
        Readout("Android frame timings", $"{pkg}\n{result.Count} recent framework frames across windows\n" +
            $"Median   {result.MedianMs:N2} ms\n95th percentile   {result.P95Ms:N2} ms\n99th percentile   {result.P99Ms:N2} ms\n" +
            $"Completions per second over sample   {result.CompletionsPerSecond:N1}\n\n" +
            $"Idle gaps affect this rate. These timestamps measure Android UI work, not host display FPS.\n\nHistory saved to {file}");
    }
    void AppsPage()
    {
        if (NeedsDevice()) return;
        var search = Input("", U(210), "Filter by package");
        var system = Check("Include system", includeSystem);
        system.CheckedChanged += (_, _) => { includeSystem = system.Checked; packages = []; Run(LoadApps); };
        Row(Work("App drawer", ShowDrawer, true), search, system, Work("Refresh list", LoadApps), Work("Install APK", Install, true));
        ListBox list = new() { Height = U(216), Font = Face(), BackColor = surface, ForeColor = ink, BorderStyle = BorderStyle.FixedSingle, AccessibleName = "Installed packages" };
        Add(list);
        string Pkg() => list.SelectedItem as string ?? throw new InvalidOperationException("Refresh the list and select a package.");
        list.DoubleClick += (_, _) => Run(() => Launch(Pkg()));
        var pin = Btn("Pin to Home", () => TogglePin(Pkg()));
        list.SelectedIndexChanged += (_,_) => pin.Text = list.SelectedItem is string id && Pins.Contains(id) ? "Unpin from Home" : "Pin to Home";
        pin.Width = U(165);
        var one = Row(pin, Work("Launch", () => Launch(Pkg()), true), Work("App details", async () => Readout(Pkg(), await Android.DetailsAsync(Pkg()))),
            Work("Permissions", () => Android.SettingsAsync(Pkg())), Work("Keymap", () => Map(Pkg())), Work("Frame timings", () => FrameTimings(Pkg())));
        var two = Row(Btn("Desktop shortcut", () => Shortcut(Pkg(), false)), Btn("Start menu", () => Shortcut(Pkg(), true)),
            Work("Clear data", async () => { if (Confirm($"Permanently erase all local data for {Pkg()}?")) await Android.ClearAsync(Pkg()); }),
            Work("Uninstall", async () => { if (Confirm($"Uninstall {Pkg()} and delete its local data?")) { await Android.UninstallAsync(Pkg()); await LoadApps(); } }));
        void Filter()
        {
            list.BeginUpdate(); list.Items.Clear();
            list.Items.AddRange(packages.Where(p => p.Contains(search.Text, StringComparison.OrdinalIgnoreCase)).ToArray());
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            list.EndUpdate();
            one.Enabled = two.Enabled = list.Items.Count > 0;
        }
        search.TextChanged += (_, _) => Filter(); Filter();
        Hint("Refresh reads Android’s package manager. Select the base and split APKs together for one app.");
    }
    Task Map(string package) => Android.ShowKeymapAsync(this, package, Path.Combine(store.Root, "keymaps", current!.Id));
    readonly Dictionary<string,PlayerWindow> players = [];
    Task ShowDrawer() => Drawer.ShowAsync(this, Vm!, Launch, paper.GetBrightness() < .5f);
    PlayerWindow Player()
    {
        if (!players.TryGetValue(current!.Id, out var view))
            players[current.Id] = view = new PlayerWindow(Vm!);
        return view;
    }
    void PlayerPage()
    {
        if (NeedsDevice()) return;
        Row(Btn("Toggle fullscreen", () => Player().ToggleFullscreen(), true),
            Work("App drawer", ShowDrawer), Btn("Toggle FPS", () => Player().ToggleOverlay()));
        Hint("Press F11 to leave fullscreen. The FPS overlay is off by default.");
        Hint("Use the emulator window for live video, mouse gestures, keyboard input and resizing. These controls target the selected device.");
        Row(Work("Direct control", DirectControl), Work("Check input", () => ProbeInput("Android input",true)));
        Section("Navigation");
        Row(Work("Back", () => Android.KeyAsync(4)), Work("Home", () => Android.KeyAsync(3)), Work("Recent apps", () => Android.KeyAsync(187)),
            Work("Rotate", Android.RotateAsync), Work("Lock / wake", () => Android.KeyAsync(26)));
        Row(Work("Volume −", () => Android.KeyAsync(25)), Work("Volume +", () => Android.KeyAsync(24)), Work("Mute", () => Android.KeyAsync(164)));
        Section("Tools");
        Row(Btn("Capture studio", () => Navigate("Studio")), Work("Copy screenshot", CopyFrame));
        Row(Work("Install APK", Install, true), Work("Screenshot", SaveFrame), Work("Keymap", () => Map("android")), Work("Transfer file", async () =>
        {
            using var f = new OpenFileDialog();
            if (f.ShowDialog(this) == DialogResult.OK) Say(await Android.PushAsync(f.FileName));
        }));
        Hint("Drop ordinary files to copy them to Downloads. Open Apps for a package-specific keymap.");
    }
}





