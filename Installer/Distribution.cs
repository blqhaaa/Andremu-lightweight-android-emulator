using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Andremu.Setup;

/// <summary>Install only a flat build payload. Never walk or recursively remove an
/// installed tree. Stage files and roll back moves if registration fails.</summary>
internal sealed class Distribution(string directory)
{
    public const string App = "Andremu.exe", Removal = "Uninstall.exe";
    const string Manifest = "Andremu.install.json";
    readonly string root = Path.GetFullPath(directory);
    public string Executable => Path.Combine(root, App);
    public string Uninstaller => Path.Combine(root, Removal);
    public static Version Version => typeof(Distribution).Assembly.GetName().Version!;
    record Inventory(Version Version, Dictionary<string, string> Files);
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static void CheckName(string file)
    {
        if (file.Length is 0 or > 180 || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            file.EndsWith('.') || file != file.Trim() || Names.Equals(file, Manifest) ||
            file != Path.GetFileName(file))
            throw new InvalidDataException("Unsafe file in the install inventory.");
    }

    static void CheckLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Setup will not follow a link at " + path);
    }

    static Inventory Stage(string stage)
    {
        var files = new Dictionary<string, string>(Names);
        Assembly assembly = typeof(Distribution).Assembly;
        foreach (string resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith("payload/", StringComparison.Ordinal)) continue;
            string name = resource["payload/".Length..];
            CheckName(name);
            string path = Path.Combine(stage, name);
            using (var embedded = assembly.GetManifestResourceStream(resource)!)
            using (var dest = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                embedded.CopyTo(dest);
                dest.Flush(true);
                embedded.Position = 0;
                files.Add(name, Convert.ToHexString(SHA256.HashData(embedded)));
            }
            if (Hash(path) != files[name]) throw new IOException("File verification failed for " + name);
        }
        foreach (var required in new[] { App, "Andremu.dll", "Andremu.deps.json", "Andremu.runtimeconfig.json", "andremu_core.dll" })
            if (!files.ContainsKey(required)) throw new InvalidDataException($"Missing installer resource {required}.");
        string self = Environment.ProcessPath!;
        File.Copy(self, Path.Combine(stage, Removal));
        files.Add(Removal, Hash(self));
        var inventory = new Inventory(Version, files);
        File.WriteAllText(Path.Combine(stage, Manifest), JsonSerializer.Serialize(inventory));
        return inventory;
    }

    Inventory? Inspect(bool uninstall)
    {
        if (!Directory.Exists(root)) return null;
        CheckLink(root);
        if (!Directory.EnumerateFileSystemEntries(root).Any()) return null;
        string marker = Path.Combine(root, Manifest);
        if (!File.Exists(marker))
            throw new IOException("Another installation already occupies " + root);
        CheckLink(marker);
        if (new FileInfo(marker).Length > 256 * 1024) throw new InvalidDataException("Invalid install inventory.");
        var inventory = JsonSerializer.Deserialize<Inventory>(File.ReadAllText(marker));
        if (inventory?.Files == null || inventory.Version == null || !inventory.Files.ContainsKey(Removal)
            || !inventory.Files.Keys.Contains(App, Names)
            || inventory.Files.Keys.Distinct(Names).Count() != inventory.Files.Count)
            throw new InvalidDataException("Missing install inventory.");
        if (!uninstall && inventory.Version > Version)
            throw new InvalidOperationException("A newer version is installed. Download a current installer.");
        foreach (var (name, hash) in inventory.Files)
        {
            CheckName(name);
            string path = Path.Combine(root, name);
            if (!File.Exists(path)) continue;
            CheckLink(path);
            if (!Names.Equals(Hash(path), hash))
                throw new IOException($"The installed file {name} has changed. Move it out of the installation folder first.");
        }
        return inventory;
    }

    public void Install(Action register)
    {
        Directory.CreateDirectory(root);
        var previous = Inspect(false);
        string stage = root + ".new-" + Guid.NewGuid().ToString("N");
        string backup = root + ".backup-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stage);
        var moved = new List<string>();
        var added = new List<string>();
        try
        {
            var next = Stage(stage);
            Directory.CreateDirectory(backup);
            try
            {
                if (previous != null)
                    foreach (string name in previous.Files.Keys.Append(Manifest))
                    {
                        var path = Path.Combine(root, name);
                        if (!File.Exists(path)) continue;
                        File.Move(path, Path.Combine(backup, name));
                        moved.Add(name);
                    }
                foreach (string name in next.Files.Keys.Append(Manifest))
                {
                    File.Move(Path.Combine(stage, name), Path.Combine(root, name));
                    added.Add(name);
                }
                register();
            }
            catch
            {
                foreach (var name in added) File.Delete(Path.Combine(root, name));
                foreach (var name in moved) File.Move(Path.Combine(backup, name), Path.Combine(root, name));
                Directory.Delete(backup);
                throw;
            }
            ClearScratch(backup);
        }
        finally { ClearScratch(stage); }
    }

    static void ClearScratch(string folder)
    {
        CheckLink(folder);
        foreach (var file in Directory.EnumerateFiles(folder)) File.Delete(file);
        Directory.Delete(folder);
    }

    public void Remove(Action unregister)
    {
        var inventory = Inspect(true) ?? throw new IOException("No matching installation found.");
        string backup = root + ".remove-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(backup);
        var moved = new List<string>();
        // Windows locks the running image until exit. Move that image only into
        // the user's temp directory. The regular Windows temp cleanup can reclaim it.
        string? movedSelf = null;
        try
        {
            if (Names.Equals(Environment.ProcessPath, Uninstaller))
            {
                string temp = Path.GetTempPath();
                if (!Names.Equals(Path.GetPathRoot(temp), Path.GetPathRoot(root)))
                    temp = Directory.CreateDirectory(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp")).FullName;
                string image = Path.Combine(temp, $"Andremu-{Guid.NewGuid():N}.tmp");
                File.Move(Uninstaller, image);
                movedSelf = image;
            }
            foreach (string name in inventory.Files.Keys.Append(Manifest))
            {
                string path = Path.Combine(root, name);
                if (!File.Exists(path)) continue;
                File.Move(path, Path.Combine(backup, name));
                moved.Add(name);
            }
            unregister();
        }
        catch
        {
            foreach (var name in moved) File.Move(Path.Combine(backup, name), Path.Combine(root, name));
            if (movedSelf != null && !File.Exists(Uninstaller)) File.Move(movedSelf, Uninstaller);
            Directory.Delete(backup);
            throw;
        }
        ClearScratch(backup);
        if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
    }
}
