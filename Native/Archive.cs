using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Andremu;

// Android overlays can contain absolute references to another machine's writable files.
// Flatten only known partitions from a stopped VM, never ingest a guest-provided backing path.
internal sealed partial class Store
{
    static readonly string[] Partitions = ["userdata-qemu.img", "encryptionkey.img", "sdcard.img"];
    sealed record ArchiveInfo(int Format, Machine Device, Dictionary<string, string> Hashes);

    internal static async Task<string> CopyAsync(Stream source, Stream output, long limit, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int n;
        while ((n = await source.ReadAsync(buffer, token)) > 0)
        {
            if ((limit -= n) < 0) throw new InvalidDataException("Partition exceeds the size limit.");
            hash.AppendData(buffer, 0, n);
            await output.WriteAsync(buffer.AsMemory(0, n), token);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    static async Task ConvertAsync(string sdk, string input, string output, CancellationToken token)
    {
        string tool = Path.Combine(sdk, "emulator", "qemu-img.exe");
        if (!File.Exists(tool)) throw new IOException("This SDK lacks emulator/qemu-img.exe. Update Android Emulator for offline disk transfer.");
        var start = new ProcessStartInfo(tool) { WorkingDirectory = Path.GetDirectoryName(tool)!, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "convert", "-f", "qcow2", "-O", "raw", input, output }) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(45));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } throw; }
        if (process.ExitCode != 0) throw new IOException("Cannot flatten stopped device. " + await errors);
    }
    public async Task ExportAsync(string sdk, Machine m, string path, CancellationToken token)
    {
        using var guard = Exclusive(m);
        if (!File.Exists(Path.Combine(Folder(m), Partitions[0]))) throw new IOException("Boot and shut down the device once before exporting.");
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        var raw = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".raw");
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                var info = new ArchiveInfo(1, m, new());
                foreach (var name in Partitions)
                {
                    var pathIn = Path.Combine(Folder(m), name);
                    if (File.Exists(pathIn + ".qcow2"))
                    {
                        CheckSpace(Root, (long)m.DiskGb << 30);
                        await ConvertAsync(sdk, pathIn + ".qcow2", raw, token);
                        pathIn = raw;
                    }
                    if (!File.Exists(pathIn)) continue;
                    using (var file = File.OpenRead(pathIn))
                    using (var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open())
                        info.Hashes[name] = await CopyAsync(file, entry, 64L << 30, token);
                    File.Delete(raw);
                }
                using var json = zip.CreateEntry("device.json").Open();
                await JsonSerializer.SerializeAsync(json, info, Json, token);
            }
            File.Move(tmp, path, true);
        }
        finally { File.Delete(raw); File.Delete(tmp); }
    }

    public async Task<Machine> ImportAsync(string sdk, string path, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.Entries.Count is < 2 or > 4 || zip.GetEntry("device.json") is not { Length: < 16384 } json)
            throw new InvalidDataException("Unrecognized device archive.");
        ArchiveInfo info;
        using (var stream = json.Open())
        using (var buffer = new MemoryStream())
        {
            await CopyAsync(stream, buffer, 16384, token);
            info = JsonSerializer.Deserialize<ArchiveInfo>(buffer.ToArray())!;
        }
        if (info is not { Format: 1, Device: not null, Hashes: not null } || !info.Hashes.ContainsKey(Partitions[0])
            || info.Hashes.Count != zip.Entries.Count - 1 || info.Hashes.Keys.Any(k => !Partitions.Contains(k) || zip.GetEntry(k) == null))
            throw new InvalidDataException("Missing or unexpected archive contents.");
        info.Device.Validate();
        var m = info.Device with { Id = Machine.NewId(), Name = info.Device.Name[..Math.Min(40, info.Device.Name.Length)] + " copy" };
        long size = 0;
        foreach (var key in info.Hashes.Keys)
        {
            var bytes = zip.GetEntry(key)!.Length;
            if (bytes <= 0 || bytes > (64L << 30)) throw new InvalidDataException("Invalid partition size.");
            size += bytes;
        }
        CheckSpace(Home, size + (2L << 30));
        await CreateAsync(sdk, m, token, async dir =>
        {
            foreach (var (key, hash) in info.Hashes)
            {
                var item = zip.GetEntry(key)!;
                using var src = item.Open();
                using var dst = File.Open(Path.Combine(dir, key), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                if (await CopyAsync(src, dst, item.Length, token) != hash || dst.Length != item.Length)
                    throw new InvalidDataException("Partition checksum mismatch. The copy was not registered.");
                dst.Position = 0;
                var header = new byte[4];
                dst.ReadExactly(header);
                if (header.SequenceEqual(new byte[] { 0x51, 0x46, 0x49, 0xfb }))
                    throw new InvalidDataException("Expected a raw partition, found QCOW.");
            }
        });
        return m;
    }
}
