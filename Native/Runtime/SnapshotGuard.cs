using System.Security.Cryptography;
using System.Text.Json;

namespace Andremu;

// Android owns RAM, disk and snapshot formats. Record only enough to avoid
// restoring a known incompatible or interrupted ANDREMU save.
internal sealed class SnapshotGuard(string root, string home, Machine machine, string gpu)
{
    private readonly string folder = Path.Combine(home, machine.Id + ".avd");

    private string Marker(string name)
    {
        if (!EmulatorPolicy.ValidSnapshot(name)) throw new ArgumentException("Invalid snapshot name.");
        return Path.Combine(folder, ".andremu-snapshot-" + name + ".stamp");
    }

    private string Fingerprint()
    {
        static string PackageVersion(string path)
        {
            var properties = Path.Combine(path, "source.properties");
            if (!File.Exists(properties)) return "";
            if (new FileInfo(properties).Length > 262144) throw new InvalidDataException("Invalid SDK package metadata.");
            using var stream = File.OpenRead(properties);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        var settings = new
        {
            hardware = machine.Hardware().OrderBy(p => p.Key, StringComparer.Ordinal),
            machine.Image,
            machine.SoftwareCpu,
            gpu,
            emulator = PackageVersion(Path.Combine(root, "emulator")),
            guest = PackageVersion(Path.Combine(root, machine.Image.Replace(';', Path.DirectorySeparatorChar)))
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(settings)));
    }

    internal string[] Names(string output)
    {
        var names = EmulatorPolicy.SnapshotNames(output);
        var dir = Path.Combine(folder, "snapshots");
        if (!Directory.Exists(dir)) return names;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        // Some SDK releases omit imported or file-backed saves from the console table.
        var disk = Directory.EnumerateDirectories(dir, "*", options)
            .Where(s => File.Exists(Path.Combine(s, "snapshot.pb")))
            .Select(s => Path.GetFileName(s)).Where(EmulatorPolicy.ValidSnapshot);
        return names.Union(disk, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal void Validate(string name)
    {
        var path = Marker(name);
        if (!File.Exists(path)) return; // A native SDK snapshot. Its loader checks compatibility.
        if (new FileInfo(path).Length != 64 || File.ReadAllText(path) != Fingerprint())
            throw new InvalidDataException("Snapshot save was interrupted or the hardware, renderer or SDK changed. Return to the original configuration or create a new snapshot.");
    }

    internal void Begin(string name) => Store.Write(Marker(name), "pending");
    internal void Complete(string name) => Store.Write(Marker(name), Fingerprint());
    internal void Remove(string name) => File.Delete(Marker(name));
}
