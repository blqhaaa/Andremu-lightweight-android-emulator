using System.Diagnostics;
using System.Text.Json;

namespace Andremu;

// Opt-in, always creates a fresh test AVD. Never selects a personal Android session.
internal static class Live
{
    internal static async Task Run(string[] args)
    {
        if (args.Length < 3 || !Guest.IsPackage(args[2]))
            throw new ArgumentException("--live <SDK> <trusted.apk> <package> [image] [cycles]");
        var sdk = Path.GetFullPath(args[0]);
        var file = Path.GetFullPath(args[1]);
        var pkg = args[2];
        var m = new Machine { Image = args.Length > 3 ? args[3] : Machine.DefaultImage };
        int cycles = args.Length > 4 ? Math.Clamp(int.Parse(args[4]), 1, 20) : 1;
        if (Sdk.Problem(sdk, m.Image) is string issue) throw new IOException(issue);
        var root = Path.GetFullPath(Path.Combine("release", "live", m.Id));
        Console.WriteLine("Reports and test data: " + root);
        var store = new Store(root);
        store.Load();
        using var max = new CancellationTokenSource(TimeSpan.FromMinutes(20 * cycles));
        using var vm = new Session(sdk, store.Home, m);
        vm.Log += Console.WriteLine;
        var guest = new Guest(vm);
        var log = new List<object>();
        async Task Timed(string operation, Func<Task> action)
        {
            var clock = Stopwatch.StartNew();
            await action();
            log.Add(new { operation, ms = clock.Elapsed.TotalMilliseconds });
            Store.Write(Path.Combine(root, "events.json"), JsonSerializer.Serialize(log, Store.Json));
        }
        try
        {
            await store.CreateAsync(sdk, m, max.Token);
            for (int i = 0; i < cycles; i++)
            {
                await Timed("cold-boot", () => vm.StartAsync("cold", max.Token));
                await guest.KeyAsync(3);
                await Benchmark.Record(root, vm.Process!, 15, "B - launcher", max.Token, null, vm.BootTime?.TotalMilliseconds, m);
                if (i == 0) await Timed("install", () => guest.InstallAsync(file));
                if (!(await guest.PackagesAsync()).Contains(pkg)) throw new IOException("Package not found after boot.");
                await Timed("launch", () => guest.LaunchAsync(pkg));
                await Task.Delay(1500, max.Token);
                var state = await vm.AdbAsync("shell", "dumpsys", "activity", "activities");
                if (!state.Split('\n').Any(line => line.Contains("ResumedActivity", StringComparison.OrdinalIgnoreCase) && line.Contains(pkg + "/")))
                    throw new IOException("Package did not become the resumed activity.");
                await guest.ScreenshotAsync(Path.Combine(root, $"app-{i}.png"));
                await Benchmark.Record(root, vm.Process!, 15, "C/D - app", max.Token, null, null, m);
                await guest.KeyAsync(3);
                await vm.PauseAsync(true);
                await vm.PauseAsync(false);
                var snapshot = "trial" + i;
                await vm.SnapshotAsync("save", snapshot);
                await Timed("snapshot-load", () => vm.SnapshotAsync("load", snapshot));
                await vm.SnapshotAsync("delete", snapshot);
                await Timed("stop", () => vm.StopAsync(false));
            }
            Console.WriteLine("PASS  live boot, APK, activity, capture, input, snapshot and shutdown.");
        }
        finally
        {
            if (vm.Active) await vm.StopAsync(false);
            if (!vm.Active && store.Machines().Any(device => device.Id == m.Id)) store.Delete(m);
        }
    }
}
