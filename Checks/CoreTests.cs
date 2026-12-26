using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Andremu;

internal static class CoreTests
{
    static void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException("FAILED: " + what); }

    internal static void Run(string temp)
    {
        Check(Core.Compatible, "native library version");
        var (total, free) = Host.Ram();
        Check(total > 1024 && free > 0 && free < total, "system memory");
        using (var self = Process.GetCurrentProcess())
        {
            var a = Host.Read(self);
            var spin = Stopwatch.StartNew();
            while (spin.ElapsedMilliseconds < 60) { }
            var b = Host.Read(self);
            Check(a.Pid == self.Id && a.WorkingSet > 1 << 20 && a.PrivateBytes > 1 << 20, "process memory");
            Check(b.CpuMs - a.CpuMs is > 10 and < 5000, "process time in milliseconds");
        }

        var store = new Store(Path.Combine(temp, "core"));
        var m = new Machine();
        var folder = store.Folder(m);
        var save = Path.Combine(folder, "snapshots", "default_boot");
        var named = Path.Combine(folder, "snapshots", "mine");
        var data = Path.Combine(folder, "userdata-qemu.img");
        void Fill()
        {
            Directory.CreateDirectory(save); Directory.CreateDirectory(named);
            File.WriteAllBytes(Path.Combine(save, "ram.bin"), new byte[300000]);
            File.WriteAllBytes(Path.Combine(named, "ram.bin"), new byte[1000]);
            File.WriteAllBytes(data, new byte[5000]);
        }
        void Kept(string what) => Check(!Directory.Exists(save) && File.Exists(Path.Combine(named, "ram.bin")) && new FileInfo(data).Length == 5000, what);
        Fill();
        Check(Host.Usage(folder).Logical == 306000, "disk usage");
        using (store.Exclusive(m))
        {
            try { store.ClearSave(m); Check(false, "running device refused"); }
            catch (IOException) { }
        }
        Check(Directory.Exists(save), "refused clear changes nothing");
        Check(store.ClearSave(m) >= 300000, "freed size");
        Kept("clearing keeps apps and named snapshots");
        Check(store.ClearSave(m) == 0, "nothing left to clear");

        File.WriteAllText(store.Config(m), "hw.gps=yes\nhw.gyroscope = yes\nhw.accelerometer=yes\nhw.sensors.light=no\n");
        store.Update(m);
        Check(File.ReadAllText(store.Config(m)).Contains("hw.sensors.light=no"), "existing sensor choices stay");
        store.Update(m with { Sensors = false });
        var text = File.ReadAllText(store.Config(m));
        Check(Machine.SensorKeys.All(k => text.Contains(k + "=no")) && !text.Contains("hw.gyroscope = yes") && text.Contains("hw.accelerometer=yes"), "sensors off, rotation kept");
        Check(!store.Machines().Single(x => x.Id == m.Id).Sensors, "sensor choice stored");
        store.Update(m);
        text = File.ReadAllText(store.Config(m));
        Check(Machine.SensorKeys.All(k => text.Contains(k + "=yes")), "sensors restored");
        Fill();
        store.Update(m with { FastStart = false });
        Kept("normal start drops the outdated save only");
        var plain = EmulatorPolicy.Launch("C:/sdk", store.Home, m with { FastStart = false }, 5554, "quick");
        Check(plain.ArgumentList.Contains("-no-snapshot") && !EmulatorPolicy.Launch("C:/sdk", store.Home, m, 5554, "quick").ArgumentList.Contains("-no-snapshot"), "fast start flag");

        Check(Machine.SuggestImage(8000).Contains("android-33") && Machine.SuggestImage(16000) == Machine.DefaultImage, "suggested Android");
        Check(m.Tune("Nano").Cores == 2 && m.Sensors && m.FastStart, "profile and old device defaults");
        store.Save(store.Load() with { ScreenRest = 9 });
        Check(store.Load().ScreenRest == 1, "invalid screen setting");
        Check(Core.Decide(0, Core.Window.Hidden, false, 1 << 30, 1 << 30) == Core.Rest.Stay
            && Core.Decide(1, Core.Window.Hidden, false, 59000, 59000) == Core.Rest.Stay
            && Core.Decide(1, Core.Window.Hidden, false, 61000, 61000) == Core.Rest.Sleep
            && Core.Decide(1, Core.Window.Visible, false, 0, 700000) == Core.Rest.Stay
            && Core.Decide(2, Core.Window.Visible, false, 0, 700000) == Core.Rest.Sleep
            && Core.Decide(1, Core.Window.Front, true, 0, 0) == Core.Rest.Wake, "screen rest rules");
        Console.WriteLine("PASS  Rust core, disk clearing, sensors and screen rest");
    }

    [DllImport("user32")] static extern bool ShowWindow(nint window, int command);

    // --core <SDK> <image> <sensors>. Uses a fresh device and deletes it afterwards.
    internal static async Task Live(string[] args)
    {
        var sdk = Path.GetFullPath(args[0]);
        var m = new Machine { Image = args[1], Sensors = args[2] == "on" }.Tune("Nano");
        var store = new Store(Path.GetFullPath(Path.Combine("release", "live", m.Id)));
        store.Load();
        using var max = new CancellationTokenSource(TimeSpan.FromMinutes(9));
        using var vm = new Session(sdk, store.Home, m);
        vm.Log += line => Console.WriteLine("  " + line);
        async Task<string> Shell(string s) => (await vm.AdbAsync(max.Token, "shell", s)).Trim();
        // Reads without going through the session, which would wake the screen.
        string Raw(string command)
        {
            var info = new ProcessStartInfo(Path.Combine(sdk, "platform-tools", "adb.exe")) { RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var a in new[] { "-s", vm.Serial!, "shell", command }) info.ArgumentList.Add(a);
            using var p = Process.Start(info)!;
            return p.StandardOutput.ReadToEnd().Trim();
        }
        async Task<double> Cpu(int seconds)
        {
            var a = Host.Read(vm.Process!); await Task.Delay(seconds * 1000, max.Token); var b = Host.Read(vm.Process!);
            return Math.Round((b.CpuMs - a.CpuMs) / (seconds * 10.0), 1);
        }
        async Task<bool> Until(Func<bool> test, int seconds)
        {
            for (var c = Stopwatch.StartNew(); c.Elapsed.TotalSeconds < seconds;) { vm.Watch(1); if (test()) return true; await Task.Delay(300, max.Token); }
            return false;
        }
        const string awake = "dumpsys power | grep mWakefulness=";
        try
        {
            await store.CreateAsync(sdk, m, max.Token);
            await vm.StartAsync("quick", max.Token);
            Console.WriteLine($"boot {vm.BootTime!.Value.TotalSeconds:N0} s, cores {await Shell("nproc")}");
            // Shared storage and the first app can become ready some seconds after boot completes.
            await Shell("settings put global andremu_check kept; for i in $(seq 25); do echo kept > /sdcard/Download/kept.txt; [ -s /sdcard/Download/kept.txt ] && break; sleep 1; done; am start -a android.settings.SETTINGS");
            var dump = "";
            for (int i = 0; i < 25 && !dump.Contains("PROFILEDATA"); i++) { await Task.Delay(1000, max.Token); dump = await Shell(PlayerWindow.SampleScript); }
            var app = PlayerWindow.FocusedPackage(dump);
            Check(app != null && dump.Contains("PROFILEDATA"), "combined frame sample: " + dump[..Math.Min(200, dump.Length)]);
            var first = PlayerWindow.FrameRate(dump, 0);
            (double? Fps, long Last) second = (null, first.Last);
            for (int i = 0; i < 8 && second.Fps == null; i++)
            {
                await Shell("input swipe 250 700 250 200 200; input swipe 250 200 250 700 200");
                dump = await Shell(PlayerWindow.SampleScript);
                second = PlayerWindow.FrameRate(dump, second.Last);
            }
            Check(first.Last > 0 && second.Fps > 0, "live frame rate");
            Console.WriteLine($"focus {app}, {second.Fps:N0} fps");
            Console.WriteLine(await Shell("am start -n org.chromium.webview_shell/.WebViewBrowserActivity -d 'data:text/html,<style>@keyframes%20a{to{transform:rotate(360deg)}}div{width:300px;height:300px;background:linear-gradient(red,blue);animation:a%202s%20linear%20infinite}</style><div></div>'"));
            await Task.Delay(40000, max.Token);
            Console.WriteLine("front: " + PlayerWindow.FocusedPackage(await Shell(PlayerWindow.SampleScript)));
            Console.WriteLine($"drawing, visible: {await Cpu(20)}% of one core, {Host.Read(vm.Process!).WorkingSet >> 20} MiB");
            var window = vm.Process!.MainWindowHandle;
            vm.Process.Refresh();
            window = vm.Process.MainWindowHandle;
            ShowWindow(window, 9);
            await Task.Delay(500, max.Token);
            var seen = Core.Look(vm.Process.Id);
            Check(window != 0 && seen is Core.Window.Front or Core.Window.Visible, $"emulator window seen: {window} {vm.Process.MainWindowTitle} {seen}");
            ShowWindow(window, 6);
            await Task.Delay(500, max.Token);
            Check(Core.Look(vm.Process.Id) == Core.Window.Hidden, "minimized window seen");
            Console.WriteLine($"drawing, minimized: {await Cpu(15)}% of one core");
            Check(await Until(() => vm.Resting, 75), "rest while minimized");
            await Task.Delay(8000, max.Token);
            Check(!Raw(awake).Contains("Awake"), "screen is off");
            Console.WriteLine($"drawing, resting: {await Cpu(20)}% of one core");
            ShowWindow(window, 9);
            var clock = Stopwatch.StartNew();
            Check(await Until(() => !vm.Resting, 10), "wake when restored");
            Check(Raw(awake).Contains("Awake"), "screen is on");
            Console.WriteLine($"woke in {clock.ElapsedMilliseconds} ms");
            ShowWindow(window, 6);
            Check(await Until(() => vm.Resting, 75), "second rest");
            await Shell("echo kept > /sdcard/Download/late.txt");
            await vm.StopAsync(false);
            var before = Host.Usage(store.Folder(m));
            await vm.StartAsync("quick", max.Token);
            Console.WriteLine($"fast start {vm.BootTime!.Value.TotalSeconds:N1} s, save and data {before.Physical >> 20} MiB");
            Check(Raw(awake).Contains("Awake"), "screen on after closing while resting");
            await vm.StopAsync(false);
            var freed = store.ClearSave(m);
            Check(freed > 100 << 20 && !Directory.Exists(Path.Combine(store.Folder(m), "snapshots", "default_boot")), "save cleared");
            await vm.StartAsync("quick", max.Token);
            Check(await Shell("settings get global andremu_check; for i in $(seq 25); do [ -s /sdcard/Download/kept.txt ] && break; sleep 1; done; cat /sdcard/Download/kept.txt /sdcard/Download/late.txt") is var kept && kept.Split('\n').Count(l => l.Trim() == "kept") == 3, "settings and files kept: " + kept);
            Console.WriteLine($"cleared {freed >> 20} MiB, settings and files kept, normal start {vm.BootTime!.Value.TotalSeconds:N0} s");
            Console.WriteLine("PASS  live core");
        }
        finally
        {
            if (vm.Active) await vm.StopAsync(false);
            if (!vm.Active && store.Machines().Any(d => d.Id == m.Id)) store.Delete(m);
        }
    }
}
