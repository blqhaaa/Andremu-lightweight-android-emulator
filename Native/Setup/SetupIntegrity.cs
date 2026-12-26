using System.Security.Cryptography;

namespace Andremu;

public static partial class Sdk
{
    public static Task<string> VerifyAsync(string root, string image, IProgress<string> progress, CancellationToken token) =>
        Task.Run(() => CheckFilesAsync(root, image, false, progress, token), token);

    internal static async Task<string> CheckFilesAsync(string root, string image, bool baseline,
        IProgress<string> progress, CancellationToken token)
    {
        if (!ValidRoot(root)) throw new ArgumentException(PathError);
        if (!ImagePresent(root, image)) throw new InvalidDataException("Missing kernel, ramdisk, system image or metadata. Repair the SDK image.");
        var dir = ImageDirectory(root, image);
        var receipt = Path.Combine(root, ".andremu-" + image.Replace(';', '-') + ".sha256");
        var files = new DirectoryInfo(dir).EnumerateFiles().Where(f =>
            f.Extension.Equals(".img", StringComparison.OrdinalIgnoreCase) || f.Name.StartsWith("kernel-", StringComparison.Ordinal))
            .OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
        var hashes = new List<string>();
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            progress.Report($"Computing SHA-256 • {file.Name} ({file.Length >> 20} MiB)");
            await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
            hashes.Add(Convert.ToHexString(await SHA256.HashDataAsync(stream, token)) + "  " + file.Name);
        }
        if (baseline)
        {
            var temp = receipt + "." + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllLinesAsync(temp, hashes, token);
                File.Move(temp, receipt, overwrite: true);
            }
            finally { File.Delete(temp); }
            return "Android SDK installed. Saved local SHA-256 fingerprints.";
        }
        if (!File.Exists(receipt))
            return "Image files present. No installation fingerprint for this SDK. Authenticity unverified.";
        if (new FileInfo(receipt).Length > 65536 || !hashes.SequenceEqual(await File.ReadAllLinesAsync(receipt, token)))
            throw new InvalidDataException("Image changed since installation. Check for SDK updates or reinstall into a clean SDK.");
        return "Image SHA-256 hashes match the installation record.";
    }
}
