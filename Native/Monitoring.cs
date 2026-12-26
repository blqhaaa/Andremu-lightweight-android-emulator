using System.Diagnostics;
using System.Text.Json;

namespace Andremu;

internal sealed partial class Shell
{
    Label? live;
    Reading? prior;
    string displayed = "";
    void RefreshLive()
    {
        try
        {
            foreach (var id in players.Keys.Where(id => sessions.GetValueOrDefault(id)?.Active != true).ToArray())
                if (players.Remove(id, out var old)) old.Dispose();
            foreach (var (id, session) in sessions)
                if (session.Active && session.Process is { HasExited: false } p && governors.TryGetValue(id, out var control))
                    control.Apply(p, prefs);
            if (!busy && displayed != State && page is "Home" or "Instances" or "Player" or "Studio" or "Apps" or "Snapshots" or "Performance")
            {
                Navigate(page); return;
            }
            UpdateState();
            if (live == null) return;
            using var self = Process.GetCurrentProcess();
            var vm = Vm?.Process;
            var point = Host.Read(vm ?? self);
            var governor = current == null ? null : governors.GetValueOrDefault(current.Id);
            var diff = prior != null && prior.Pid == point.Pid ?
                $"Host CPU  {point.HostCpu(prior):N1}%      Process CPU  {point.Cpu(prior):N2}%\nProcess I/O delta    Read  {(point.ReadBytes - prior.ReadBytes) / 1024.0:N1} KiB      Written  {(point.WriteBytes - prior.WriteBytes) / 1024.0:N1} KiB" :
                "Collecting the next CPU and I/O sample…";
            live.Text = $"{(vm == null ? "Manager" : "Emulator")} PID {point.Pid}    ·    {point.FreeMiB:N0} MiB host RAM available\n" +
                $"Resident  {point.WorkingSet / 1048576.0:N1} MiB      Private commit  {point.PrivateBytes / 1048576.0:N1} MiB\n{diff}\n" +
                (vm == null ? "" : governor?.Pressure == true ? "Low memory. Save your work and stop unused devices." : governor?.Economy == true ? "Eco scheduling active" : "Standard scheduling");
            prior = point;
            Arrange();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        { Say("Runtime measurement unavailable. " + ex.Message); }
    }

    void PerformancePage()
    {
        if (current != null)
            Strip(("Profile", current.Profile), ("Guest request", $"{current.Ram} MiB"), ("Renderer", Active ? Vm!.Graphics : current.Gpu),
                ("Last boot", Vm?.BootTime is TimeSpan t ? $"{t.TotalSeconds:N2} s" : "Unavailable"));
        Section("Live resources");
        live = Txt("", 11); Add(live);
        RefreshLive();
        Hint("Three-second samples. Resident memory includes shared pages. Process I/O includes device and network activity. See Apps for Android frame timings. GPU memory is unavailable.");
        Section("Benchmark");
        var duration = Choose(["15 seconds", "60 seconds", "5 minutes", "30 minutes"], null, U(150));
        duration.AccessibleName = "Sample duration";
        var dir = Path.Combine(store.Root, "benchmarks");
        Row(duration, Btn("Record sample", () => Run(async () =>
        {
            using var self = Process.GetCurrentProcess();
            var target = Vm?.Process;
            var result = await Benchmark.Record(dir, target ?? self, new[] { 15, 60, 300, 1800 }[duration.SelectedIndex],
                target == null ? "Manager" : "Emulator", Token, startup, Vm?.BootTime?.TotalMilliseconds, Active ? current : null);
            Readout("Saved benchmark", result + "\n\n" + File.ReadAllText(result).Split("\"samples\"")[0].TrimEnd(' ', '\n', ','));
        }, true), true), Btn("Open results", () => OpenFolder(dir)));
    }

    static void OpenFolder(string dir)
    {
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }
    void SettingsPage()
    {
        Section("Appearance");
        var theme = Choose(["System", "Light", "Dark"], prefs.Theme, U(125));
        var scale = Choose(["90", "100", "110", "125"], prefs.Scale.ToString(), U(90));
        theme.AccessibleName = "Color theme"; scale.AccessibleName = "Scale percent";
        var compact = Check("Compact spacing", prefs.Compact);
        Row(Txt("Theme"), theme, Txt("Scale (%)"), scale, compact);

        var resume = Check("Instant resume on startup", prefs.InstantResume);
        Row(resume);
        Hint("Resume reconnects or starts your selected device with Quick Boot. Without a usable save, Android starts normally.");
        Section("Power");
        var eco = Check("Eco scheduling", prefs.Eco);
        var battery = Check("Enable on battery", prefs.BatterySaver);
        Row(eco, battery);
        string[] rests = ["Never", "When minimized", "Also after 10 minutes in the background"];
        var rest = Choose(rests, rests[prefs.ScreenRest], U(300));
        rest.AccessibleName = "Turn off unused Android screens";
        Row(Txt("Turn off unused Android screens"), rest);
        Hint("Starts one minute after you minimize the emulator and ends when you open it again. Games and apps that need the screen pause meanwhile. Choose Never to keep them running.");
        Hint("Eco lowers emulator process priority. Low available RAM also triggers this policy. No device is closed automatically.");
        Row(Btn("Save preferences", () =>
        {
            prefs = prefs with { InstantResume = resume.Checked, Theme = theme.Text, Scale = int.Parse(scale.Text), Compact = compact.Checked, Eco = eco.Checked, BatterySaver = battery.Checked, ScreenRest = rest.SelectedIndex };
            store.Save(prefs);


            Rebuild();
            Say("Preferences saved.");
        }, true));
        Section("Device and storage");
        Hint("Change display, graphics, CPUs, memory, audio and DNS on a stopped device. Configure input from Player or Apps.");
        Row(Btn("Instances", () => Navigate("Instances")), Btn("SDK setup", () => Navigate("Setup")), Btn("Open data folder", () => OpenFolder(store.Root)));
        Section("Privacy and updates");
        Hint("ANDREMU 0.6.0   /   MIT   ·   No accounts, analytics or background updates. Update manually after verifying the release checksum. Android and SDK tools have their own network behavior. Review clipboard sharing in Extended controls before copying sensitive text.");
    }
    string Report()
    {
        var ram = Host.Ram();
        var gpu = Host.Graphics();
        return $"ANDREMU {Application.ProductVersion}\n{Environment.OSVersion}   /   {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}   /   {Environment.ProcessorCount} logical processors\n" +
            $"Physical memory   {ram.Free:N0} MiB available of {ram.Total:N0} MiB\nData drive   {new DriveInfo(Path.GetPathRoot(store.Root)!).AvailableFreeSpace / 1073741824.0:N1} GiB available\n" +
            $"Firmware virtualization flag   {(Host.Firmware ? "Present" : "Not reported")}\nWindows hypervisor   {Host.Hypervisor switch { true => "Present", false => "Not detected", _ => "API unavailable" }}\n" +
            $"Display   {gpu}\nSDK    {(Sdk.Problem(prefs.SdkRoot, current?.Image ?? image) == null ? "Ready" : "Missing prerequisites")}\n" +
            $"Installed x86_64 images   {Sdk.Images(prefs.SdkRoot).Length}\nDevice   {State}   /   {current?.Profile ?? "None"}\n" +
            $"Manager startup to Shown   {startup:N0} ms";
    }
    void DiagnosticsPage()
    {
        Hint(Report());
        var sdk = prefs.SdkRoot;
        var problem = Sdk.Problem(sdk, current?.Image ?? image);
        if (problem != null) Add(Txt(problem, 10, true, accent));
        Row(Work("Check acceleration", async () => Readout("Emulator acceleration", await Session.AccelerationAsync(sdk)), true, File.Exists(Path.Combine(sdk, "emulator", "emulator.exe"))),
            Btn("SDK setup", () => Navigate("Setup")), Btn("Export report", () =>
            {
                using var f = new SaveFileDialog { Filter = "Plain text|*.txt", FileName = "Andremu-diagnostics.txt" };
                if (f.ShowDialog(this) == DialogResult.OK) Store.Write(f.FileName, Report());
            }));
        Hint("Enable virtualization in firmware and Windows Hypervisor Platform if needed. Reboot after changing Windows features. Use Safe boot to isolate graphics failures.");
        Section("Local activity");
        Row(Btn("Boot log", () => Readout("Last 200 messages", string.Join("\n", Vm!.RecentLog)), false, Vm != null),
            Work("Guest memory", async () => Readout("Android memory", await Vm!.AdbAsync("shell", "cat", "/proc/meminfo")), false, Online),
            Btn("Refresh", () => Navigate(page)));
        Hint("The exported report excludes local paths, names, packages and boot logs.");
        foreach (var warning in store.Warnings.Distinct().Take(8)) Hint(warning);
    }
}


