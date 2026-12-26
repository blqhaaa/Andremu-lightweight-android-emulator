using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

namespace Andremu;

public static class RuntimeTests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Runtime test failed: " + message);
    }

    static async Task Expect<T>(Func<Task> call) where T : Exception
    {
        try { await call(); }
        catch (T) { return; }
        throw new Exception("Runtime test expected " + typeof(T).Name);
    }

    public static void Run() => Task.Run(Suite).GetAwaiter().GetResult();

    static async Task Suite()
    {
        var sdk = Directory.CreateTempSubdirectory("andremu-tests-").FullName;
        var home = Directory.CreateDirectory(Path.Combine(sdk, "avd home")).FullName;
        var vm = new Machine();
        using var session = new Session(sdk, home, vm);
        try
        {
            var launch = EmulatorPolicy.Launch(sdk, home, vm, 5554, "quick");
            Check(!launch.UseShellExecute && launch.Environment["ANDROID_AVD_HOME"] == home, "private AVD home");
            Check(!launch.Environment.ContainsKey("ADB_SERVER_SOCKET") && !launch.Environment.ContainsKey("ANDROID_ADB_SERVER_ADDRESS"), "local ADB");
            Check(!launch.ArgumentList.Contains("-no-window") && !launch.ArgumentList.Contains("-wipe-data"), "native display and persistent data");
            var safe = EmulatorPolicy.Launch(sdk, home, vm with { SoftwareCpu = true }, 5556, "safe");
            Check(safe.ArgumentList.Contains("-Vulkan") && safe.ArgumentList.Contains("-no-snapshot") && safe.ArgumentList.Contains("software") &&
                  safe.ArgumentList.Contains("-no-audio") && safe.Environment["ANDROID_I_WANT_MY_TCG"] == "yes", "safe boot");
            Check(EmulatorPolicy.Launch(sdk, home, vm, 5556, "cold").ArgumentList.Contains("-no-snapshot-load"), "cold boot");
            Check(!EmulatorPolicy.ValidSnapshot("../escape") && !EmulatorPolicy.ValidSnapshot("default_boot") &&
                  !EmulatorPolicy.ValidSnapshot("x\nkill") && !EmulatorPolicy.ValidSnapshot("NUL"), "snapshot input");
            Check(EmulatorPolicy.SnapshotNames("ID TAG VM SIZE DATE\n1 demo-2 12M ...\n2 default_boot 10M ...\nOK")
                  .SequenceEqual(["demo-2"]), "snapshot table");
            Check(EmulatorPolicy.GraphicsFailure("Failed to initialize OpenGL renderer") &&
                !EmulatorPolicy.GraphicsFailure("GPU renderer: Host"), "graphics error detection");
            Check(EmulatorPolicy.ExplainBootFailure(["ERROR: WHPX unavailable"], "").Contains("Check acceleration"),
                "hypervisor error recovery");
            await Expect<FileNotFoundException>(() => session.StartAsync("cold", default));
            await Expect<InvalidOperationException>(() => session.AdbAsync("shell", "id"));
            File.WriteAllText(Path.Combine(home, vm.Id + ".ini"), "");
            var folder = Directory.CreateDirectory(Path.Combine(home, vm.Id + ".avd"));
            File.WriteAllText(Path.Combine(folder.FullName, "config.ini"), "");
            await Expect<FileNotFoundException>(() => session.StartAsync("quick", default));
            using (var first = new InstanceLease(home, vm.Id))
            using (var other = new InstanceLease(home, Machine.NewId()))
            {
                Check(Session.InUse(home, vm.Id), "exclusive instance lock");
                Check(first.Port != other.Port && first.Port % 2 == 0, "port pair isolation");
            }
            Check(!Session.InUse(home, vm.Id), "lease cleanup");

            // The test executable doubles as two SDK-shaped command fixtures. Production
            // binaries contain neither this code nor any switch to enable fake data.
            FixtureFiles(sdk, "emulator", "emulator.exe");
            FixtureFiles(sdk, "platform-tools", "adb.exe");
            File.Copy(Path.Combine(sdk,"emulator","emulator.exe"),Path.Combine(sdk,"emulator","qemu-system-x86_64.exe"));
            var childInfo=EmulatorPolicy.Launch(sdk,home,vm,5554,"safe");
            childInfo.ArgumentList.Add("worker-test");
            using(var pair=new EmulatorProcess(childInfo,_=>{}))
            {
                Check(SpinWait.SpinUntil(()=>pair.Current.ProcessName.StartsWith("qemu-system"),4000),"SDK child discovered");
                File.WriteAllText(Path.Combine(sdk,"child-stop"),"");
                Check(await pair.Exit.WaitAsync(TimeSpan.FromSeconds(8)) == 0,"SDK worker exit status retained");
                Check(!pair.IsAlive,"SDK child closed before launcher");
            }
            File.WriteAllText(Path.Combine(sdk, "id"), vm.Id);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await session.StartAsync("quick", timeout.Token);
            Check(session.Active && session.Ready && session.BootTime.HasValue, "boot property");
            Check(session.Graphics == "software", "one-shot graphics fallback");
            Check(await session.AdbAsync("shell", "echo", "test") == session.Serial, "targeted serial");
            await Expect<InvalidOperationException>(() => session.AdbAsync("shell", "failure"));
            await Expect<ArgumentException>(() => session.AdbAsync("kill-server"));
            Check((await session.CaptureAsync()).SequenceEqual(new byte[] { 137, 80, 78, 71, 0, 255 }), "binary capture");
            using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
                await Expect<OperationCanceledException>(() => session.AdbAsync(cancel.Token, "shell", "block"));
            Check(session.Ready, "cancelling a command must preserve the VM");
            await session.PauseAsync(true);
            Check(!session.Ready && session.Paused, "pause");
            await Expect<InvalidOperationException>(() => session.AdbAsync("shell", "id"));
            await session.PauseAsync(false);
            Check(session.Ready, "resume");
            await session.SnapshotAsync("save", "check");
            await Expect<IOException>(() => session.SnapshotAsync("save", "check"));
            await session.SnapshotAsync("load", "check");
            string revision = Path.Combine(sdk, "emulator", "source.properties");
            File.WriteAllText(revision, "Pkg.Revision=100");
            await Expect<InvalidDataException>(() => session.SnapshotAsync("load", "check"));
            File.Delete(revision);
            new SnapshotGuard(sdk, home, vm, "software").Begin("check");
            await Expect<InvalidDataException>(() => session.SnapshotAsync("load", "check"));
            await session.SnapshotAsync("delete", "check");
            Check((await session.SnapshotsAsync()).Length == 0, "snapshot delete");
            await session.StopAsync(false);
            Check(!session.Active && !Session.InUse(home, vm.Id), "normal close");
            File.Delete(Path.Combine(sdk, "stop"));
            await session.StartAsync("safe", timeout.Token);
            await session.PowerOffAsync();
            Check(!session.Active && !Session.InUse(home, vm.Id), "Android power off");
            File.Delete(Path.Combine(sdk, "stop"));
            File.WriteAllText(Path.Combine(sdk, "id"), "another-device");
            await Expect<InvalidDataException>(() => session.StartAsync("safe", timeout.Token));
            Check(!session.Ready && !File.Exists(Path.Combine(sdk, "stop")), "do not target another device");
            await session.StopAsync(true);
            Check(!session.Active, "explicit force stop");
            File.WriteAllText(Path.Combine(sdk, "id"), vm.Id);
            await session.StartAsync("safe", timeout.Token);
            File.WriteAllText(Path.Combine(sdk, "crash"), "");
            Check(SpinWait.SpinUntil(() => !session.Active, 4000) && session.State == "Crashed", "unexpected process exit");
            Check(!Session.InUse(home, vm.Id), "crash cleanup");
            File.Delete(Path.Combine(sdk, "crash"));
            // Start the fixture outside Session, as if a manager crashed while
            // the emulator survived. Prove that a stale PID alone cannot attach.
            int port;
            using (var probe = new InstanceLease(home, vm.Id)) port = probe.Port;
            using var orphan = Process.Start(EmulatorPolicy.Launch(sdk, home, vm, port, "safe"))!;
            try
            {
                var record = new RunningInstance(orphan.Id, orphan.StartTime.ToUniversalTime().Ticks, port, "software");
                Check(SpinWait.SpinUntil(record.OwnsConsole, 4000), "verified loopback owner");
                (record with { CreatedUtc = 1 }).Write(home, vm.Id);
                Check(!await session.TryReconnectAsync(timeout.Token), "stale PID rejected");
                record.Write(home, vm.Id);
                Check(Session.InUse(home, vm.Id), "orphan blocks conflicting disk access");
                Check(await session.TryReconnectAsync(timeout.Token) && session.Ready, "validated orphan reconnect");
                await session.StopAsync(false);
                Check(orphan.HasExited && !Session.InUse(home, vm.Id), "reconnected process cleanup");
            }
            finally { if (!orphan.HasExited) orphan.Kill(); }
        }
        finally
        {
            if (session.Active) await session.StopAsync(true);
            Directory.Delete(sdk, true);
        }
    }

    static void FixtureFiles(string sdk, string subfolder, string exe)
    {
        var path = Directory.CreateDirectory(Path.Combine(sdk, subfolder)).FullName;
        var app = Assembly.GetEntryAssembly()!.Location;
        File.Copy(Path.ChangeExtension(app, ".exe"), Path.Combine(path, exe));
        foreach (var file in new[] { app, Path.ChangeExtension(app, ".deps.json"),
                     Path.ChangeExtension(app, ".runtimeconfig.json"), typeof(Session).Assembly.Location }.Distinct())
            File.Copy(file, Path.Combine(path, Path.GetFileName(file)));
    }

    public static bool IsFixture()
    {
        string? tool = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
        if (tool is not ("emulator" or "adb" or "qemu-system-x86_64")) return false;
        string sdk = Directory.GetParent(Environment.CurrentDirectory)!.FullName;
        if (!Path.GetFileName(sdk).StartsWith("andremu-tests-", StringComparison.Ordinal))
            throw new InvalidOperationException("Bad test fixture path.");
        var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        string FileAt(string name) => Path.Combine(sdk, name);
        if(tool=="qemu-system-x86_64")
        {
            SpinWait.SpinUntil(()=>File.Exists(FileAt("child-stop")),5000);
            return true;
        }
        if(args.Contains("worker-test"))
        {
            using var child=Process.Start(new ProcessStartInfo(Path.Combine(Environment.CurrentDirectory,"qemu-system-x86_64.exe")){UseShellExecute=false,CreateNoWindow=true})!;
            child.WaitForExit();
            child.Dispose();
            Thread.Sleep(500);
            return true;
        }
        if (tool == "emulator")
        {
            if (!args.Contains("software"))
            {
                Console.Error.WriteLine("ERROR: OpenGL initialization failed");
                Environment.ExitCode = 4;
                return true;
            }
            var port = int.Parse(args[Array.IndexOf(args, "-port") + 1]);
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            var timer = Stopwatch.StartNew();
            while (!File.Exists(FileAt("stop")) && timer.Elapsed.TotalSeconds < 45)
            {
                if (File.Exists(FileAt("crash"))) { Environment.ExitCode = 5; break; }
                Thread.Sleep(20);
            }
            return true;
        }

        Check(args[0] == "-s" && args[1].StartsWith("emulator-"), "fixture ADB serial");
        if (!System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Any(ep => ep.Port == int.Parse(args[1][9..])))
        {
            Environment.ExitCode = 1;
            return true;
        }
        switch (args[2..])
        {
            case ["emu", "avd", "name"]: Console.WriteLine(File.ReadAllText(FileAt("id"))); break;
            case ["shell", "getprop", "ro.build.version.sdk"]: Console.WriteLine("37"); return true;
            case ["shell", "getprop", "sys.boot_completed"]: Console.WriteLine("1"); return true;
            case ["shell", "echo", "test"]: Console.WriteLine(args[1]); return true;
            case ["shell", "failure"]: Environment.ExitCode = 1; return true;
            case ["shell", "block"]: Thread.Sleep(15000); return true;
            case ["exec-out", "screencap", "-p"]:
                Console.Error.WriteLine("diagnostic");
                Console.OpenStandardOutput().Write(new byte[] { 137, 80, 78, 71, 0, 255 });
                return true;
            case ["emu", "avd", "snapshot", "save", "check"]: File.WriteAllText(FileAt("snapshot"), ""); break;
            case ["emu", "avd", "snapshot", "delete", "check"]: File.Delete(FileAt("snapshot")); break;
            case ["emu", "avd", "snapshot", "list"]: if (File.Exists(FileAt("snapshot"))) Console.WriteLine("1 check 2M"); break;
            case ["shell", "reboot", "-p"]:
            case ["emu", "kill"]: File.WriteAllText(FileAt("stop"), ""); break;
        }
        Console.WriteLine("OK");
        return true;
    }
}
