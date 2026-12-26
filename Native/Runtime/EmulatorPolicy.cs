using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Andremu;

internal static class EmulatorPolicy
{
    internal static string ValidId(string id) =>
        Regex.IsMatch(id, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,95}\z") && !id.EndsWith('.')
        ? id : throw new ArgumentException("Invalid Android instance ID.");

    internal static bool ValidSnapshot(string name) =>
        Regex.IsMatch(name, @"\A[a-zA-Z0-9_][a-zA-Z0-9_-]{0,63}\z") &&
        !name.Equals("default_boot", StringComparison.OrdinalIgnoreCase) &&
        !Regex.IsMatch(name, "^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase);

    internal static string[] SnapshotNames(string output)
    {
        var names = new List<string>();
        foreach (var row in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (row is "OK" or "ID" or "TAG" or "Snapshots") continue;
            // Console versions use either an ID/TAG table or one name per line.
            var columns = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var name = columns.Length == 1 ? columns[0] :
                int.TryParse(columns[0], out _) || columns[0] == "--" ? columns[1] : "";
            if (ValidSnapshot(name)) names.Add(name);
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static readonly string[] Errors = ["error", "fail", "fatal", "crash", "unsupported", "can't", "could not"];
    private static readonly string[] Graphics = ["gfxstream", "opengl", "egl", "vulkan", "graphics", "renderer", "gpu"];
    internal static bool GraphicsFailure(string line) =>
        Errors.Any(word => line.Contains(word, StringComparison.OrdinalIgnoreCase)) &&
        Graphics.Any(word => line.Contains(word, StringComparison.OrdinalIgnoreCase));

    internal static string ExplainBootFailure(string[] log, string last)
    {
        var error = log.LastOrDefault(line => line.Contains("panic", StringComparison.OrdinalIgnoreCase)
            || Errors.Any(word => line.Contains(word, StringComparison.OrdinalIgnoreCase))) ?? last;
        bool Mentions(params string[] words) => words.Any(word => error.Contains(word, StringComparison.OrdinalIgnoreCase));
        var hint = error switch
        {
            _ when Mentions("WHPX", "hypervisor", "VT-x", "AMD-V", "acceleration", "AEHD") =>
                "Run Check acceleration in Diagnostics. Check firmware virtualization and Windows Hypervisor Platform.",
            _ when Mentions("disk space", "free space", "not enough space") =>
                "Free space on the device data drive and retry.",
            _ when Mentions("AVD name", "system image", "SDK root", "system path", "kernel") =>
                "Verify the SDK and the device's exact image package in Setup.",
            _ when GraphicsFailure(error) =>
                "Try Safe boot and check for a graphics driver update.",
            _ when Mentions("snapshot") =>
                "Retry Cold boot to bypass the saved state without clearing app data.",
            _ => "Inspect the boot log in Diagnostics."
        };
        return $"{error} {hint}";
    }

    internal static ProcessStartInfo Launch(string root, string home, Machine vm, int port, string mode)
    {
        var gpu = mode == "safe" ? "software" : vm.Gpu;
        if (gpu is not ("host" or "auto" or "software") || mode is not ("quick" or "safe" or "cold"))
            throw new ArgumentException("Choose a supported graphics and boot mode.");
        var info = SdkCommand.Prepare(root, "emulator",
            "-avd", ValidId(vm.Id), "-port", port.ToString(CultureInfo.InvariantCulture),
            "-gpu", gpu, "-accel", vm.SoftwareCpu ? "off" : "on",
            "-camera-front", "none", "-camera-back", "none", "-no-metrics");
        info.Environment["ANDROID_AVD_HOME"] = Path.GetFullPath(home);
        if (vm.SoftwareCpu) info.Environment["ANDROID_I_WANT_MY_TCG"] = "yes";
        var args = info.ArgumentList;
        if (mode == "safe") { args.Add("-no-snapshot"); args.Add("-feature"); args.Add("-Vulkan"); }
        else if (!vm.FastStart) args.Add("-no-snapshot");
        else if (mode == "cold") args.Add("-no-snapshot-load");
        if (mode == "safe" || !vm.Audio) args.Add("-no-audio");
        // Lower requests live only in config.ini. Modern emulators may enforce a higher floor.
        if (vm.Ram is >= 1536 and <= 8192)
        {
            args.Add("-memory");
            args.Add(vm.Ram.ToString(CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrWhiteSpace(vm.Dns))
        {
            var servers = vm.Dns.Split(',', StringSplitOptions.TrimEntries);
            if (servers.Length > 4 || servers.Any(ip => !IPAddress.TryParse(ip, out _)))
                throw new ArgumentException("Provide up to four comma-separated DNS server IP addresses.");
            args.Add("-dns-server");
            args.Add(string.Join(",", servers));
        }
        return info;
    }
}

internal sealed class InstanceLease : IDisposable
{
    private readonly FileStream machineLock;
    private readonly FileStream portLock;
    public int Port { get; }

    private static FileStream LockFile(string home, string id) =>
        new(Path.Combine(home, EmulatorPolicy.ValidId(id) + ".andremu.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    public static bool InUse(string home, string id)
    {
        if (!Directory.Exists(home)) return false;
        try
        {
            using var lease = LockFile(home, id);
            using var running = RunningInstance.Read(home, id)?.FindAlive();
            if (running != null) return true;
            var dir = Path.Combine(home, id + ".avd");
            if (Directory.Exists(dir))
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(dir, "*.lock"))
                {
                    if (Directory.Exists(path)) return true;
                    // Some SDK releases retain an unlocked multiinstance.lock file.
                    using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return true; }
    }

    public InstanceLease(string home, string id, int? reconnect = null)
    {
        try { machineLock = LockFile(home, id); }
        catch (IOException err) { throw new IOException("Unable to lock the instance. Check whether it is already open.", err); }
        try
        {
            if (reconnect.HasValue)
            {
                Port = reconnect.Value;
                portLock = LockFile(Path.GetTempPath(), $"andremu-port-{Port}");
                return;
            }
            using var running = RunningInstance.Read(home, id)?.FindAlive();
            if (running != null) throw new IOException("Reconnect to the live instance with Quick Boot first.");
            // Reserve against our other launches and skip listeners belonging to other products.
            // ADB checks the console identity again after the emulator binds its own sockets.
            for (int p = 5554; p <= 5584; p += 2)
            {
                FileStream? reservation = null;
                try
                {
                    reservation = LockFile(Path.GetTempPath(), $"andremu-port-{p}");
                    using var console = new TcpListener(IPAddress.Loopback, p) { ExclusiveAddressUse = true };
                    using var adb = new TcpListener(IPAddress.Loopback, p + 1) { ExclusiveAddressUse = true };
                    console.Start();
                    adb.Start();
                    Port = p;
                    portLock = reservation;
                    reservation = null;
                    return;
                }
                catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException) { }
                finally { reservation?.Dispose(); }
            }
            throw new IOException("No free local emulator port pair in 5554–5585. Close a virtual device and retry.");
        }
        catch { machineLock.Dispose(); throw; }
    }

    public void Dispose()
    {
        portLock.Dispose();
        machineLock.Dispose();
    }
}

