using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Andremu;

internal sealed partial class Store(string root)
{
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public string Root { get; } = Path.GetFullPath(root);
    public string Home => Path.Combine(Root, "avd");
    public string Folder(Machine m) => Path.Combine(Home, m.Id + ".avd");
    public string Config(Machine m) => Path.Combine(Folder(m), "config.ini");
    string Manifest(Machine m) => Path.Combine(Home, m.Id + ".json");
    public HashSet<string> Warnings { get; } = [];
    string SettingsFile => Path.Combine(Root, "settings.json");

    public Preferences Load()
    {
        Directory.CreateDirectory(Home);
        if (!File.Exists(SettingsFile)) return new();
        try
        {
            var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(SettingsFile))!;
            if (p.Scale is not (90 or 100 or 110 or 125) || p.Theme is not ("System" or "Light" or "Dark") || p.ScreenRest is < 0 or > 2
                || p.Pins == null || p.Pins.Values.Any(v => v == null || v.Length > 8 || v.Any(a => !Guest.IsPackage(a)))
                || p.Recent == null || p.Recent.Values.Any(v => v == null || v.Any(a => a == null))
                || !Sdk.ValidRoot(p.SdkRoot)) throw new InvalidDataException();
            return p;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or NullReferenceException)
        {
            File.Move(SettingsFile, SettingsFile + "." + Guid.NewGuid().ToString("N") + ".bad");
            Warnings.Add("Invalid preferences backed up. Defaults restored.");
            return new();
        }
    }
    public void Save(Preferences settings) => Write(SettingsFile, JsonSerializer.Serialize(settings, Json));
    internal static void Write(string file, string text)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(text));
                stream.Flush(true);
            }
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    public List<Machine> Machines()
    {
        var items = new List<Machine>();
        foreach (var file in Directory.EnumerateFiles(Home, "am_*.json"))
        {
            try
            {
                var m = JsonSerializer.Deserialize<Machine>(File.ReadAllText(file))!;
                m.Validate();
                if (Manifest(m) != file) throw new InvalidDataException();
                items.Add(m);
            }
            catch (Exception ex) { Warnings.Add($"Cannot load {Path.GetFileName(file)}. {ex.Message}"); }
        }
        foreach (var dir in Directory.EnumerateDirectories(Home, "am_*.avd"))
            if (!File.Exists(Path.ChangeExtension(dir, "json"))) Warnings.Add($"Unregistered device preserved in {Path.GetFileName(dir)}. Inspect before removing.");
        return items.OrderBy(m => m.Name).ToList();
    }

    public static void CheckSpace(string path, long required)
    {
        if (new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace < required)
            throw new IOException($"Free at least {required / 1048576:N0} MiB on the destination drive before proceeding.");
    }
    internal FileStream Exclusive(Machine m)
    {
        m.Validate();
        if (Session.InUse(Home, m.Id)) throw new IOException("Device locked. Close its emulator before changing storage.");
        if (Directory.Exists(Folder(m)) && File.GetAttributes(Folder(m)).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Device directory cannot be a link.");
        return File.Open(Path.Combine(Home, m.Id + ".andremu.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public void Update(Machine m)
    {
        using var guard = Exclusive(m);
        if (!File.Exists(Config(m))) throw new IOException("Device configuration missing. Restore your backup or create a new device.");
        // A device that starts normally must never fall back to an outdated save.
        if (!m.FastStart) Core.ClearSave(Folder(m));
        var edits = m.Hardware();
        var before = File.ReadAllLines(Config(m));
        // Undo only what turning sensors off wrote, which is every key at once. Other choices stay.
        if (m.Sensors && Machine.SensorKeys.All(key => before.Any(l => l.Replace(" ", "") == key + "=no")))
            foreach (var key in Machine.SensorKeys) edits[key] = "yes";
        var lines = before.Where(l => !edits.ContainsKey(l.Split('=')[0].Trim()));
        var content = string.Join("\n", lines.Concat(edits.Select(pair => $"{pair.Key}={pair.Value}"))) + "\n";
        RepairTarget(m);
        // Manifest is authoritative. Reapply on launch if interrupted between the two atomic writes.
        var metadata = JsonSerializer.Serialize(m, Json);
        if (!File.Exists(Manifest(m)) || File.ReadAllText(Manifest(m)) != metadata) Write(Manifest(m), metadata);
        if (File.ReadAllText(Config(m)).Replace("\r\n", "\n") != content) Write(Config(m), content);
    }

    // avdmanager writes target=android-0 for minor API levels such as 37.2. The emulator then uses
    // hardware defaults for ancient Android, with no touchscreen and no minimum memory.
    void RepairTarget(Machine m)
    {
        var file = Path.Combine(Home, m.Id + ".ini");
        if (!File.Exists(file)) return;
        var lines = File.ReadAllLines(file);
        var target = "target=android-" + m.Api;
        if (lines.Contains(target)) return;
        Write(file, string.Join("\n", lines.Where(l => l.Split('=')[0].Trim() != "target").Append(target)) + "\n");
    }

    // A tool may exit without reading its prompt. Its exit code and output are the real result, not the closed pipe.
    public static async Task Answer(Process process, string text)
    {
        try { await process.StandardInput.WriteLineAsync(text); }
        catch (IOException) { }
        try { process.StandardInput.Close(); }
        catch (IOException) { }
    }

    public async Task CreateAsync(string sdk, Machine m, CancellationToken token, Func<string, Task>? restore = null)
    {
        m.Validate();
        if (File.Exists(Manifest(m)) || Directory.Exists(Folder(m)) || File.Exists(Path.Combine(Home, m.Id + ".ini")))
            throw new IOException("Device ID already exists.");
        if (Sdk.Problem(sdk, m.Image) is string issue) throw new InvalidOperationException(issue);
        CheckSpace(Home, 2L << 30);
        var tool = Sdk.AvdManager(sdk);
        if (!Path.IsPathFullyQualified(tool) || new[] { tool, sdk, Home }.Any(p => p.IndexOfAny(['"', '%', '!', '&', '|', '>', '<', '^', '\n', '\r']) >= 0))
            throw new IOException("Use local SDK and data paths without command-shell special characters.");
        // No display names or free-form user arguments are ever passed to the SDK batch script.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = $"/d /v:off /s /c \"\"{tool}\" create avd -n {m.Id} -k \"{m.Image}\" -p \"{Folder(m)}\"\"",
            WorkingDirectory = sdk,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["ANDROID_HOME"] = start.Environment["ANDROID_SDK_ROOT"] = sdk;
        start.Environment["ANDROID_AVD_HOME"] = Home;
        using var process = Process.Start(start) ?? throw new IOException("Cannot run avdmanager.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            await Answer(process, "no");
            await process.WaitForExitAsync(deadline.Token);
        }
        catch
        {
            if (!process.HasExited) process.Kill(true);
            throw;
        }
        if (process.ExitCode != 0 || !File.Exists(Config(m)) || !File.Exists(Path.Combine(Home, m.Id + ".ini")))
            throw new IOException("AVD creation failed. Check Java, SDK packages and disk space.\n" + await errors + await output);
        if (restore != null) await restore(Folder(m));
        Update(m);
    }

    /// <summary>Frees the Quick Boot save of a stopped device. Its apps, files and named snapshots stay.</summary>
    public long ClearSave(Machine m)
    {
        using var guard = Exclusive(m);
        return Core.ClearSave(Folder(m));
    }

    public void Delete(Machine m)
    {
        using var guard = Exclusive(m);
        var trash = Path.Combine(Root, "removed-" + m.Id);
        if (Directory.Exists(Folder(m))) Directory.Move(Folder(m), trash);
        File.Delete(Path.Combine(Home, m.Id + ".ini"));
        File.Delete(Manifest(m));
        if (Directory.Exists(trash)) Directory.Delete(trash, true);
    }
}


