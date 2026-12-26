using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Andremu;

public static partial class Sdk
{
    const string Archive = "https://dl.google.com/android/repository/commandlinetools-win-13114758_latest.zip";
    const string ToolsSha256 = "98B565CB657B012DAE6794CEFC0F66AE1EFB4690C699B78A614B4A6A3505B003";

    static async Task BootstrapAsync(string root, string tools, IProgress<string> progress, CancellationToken token)
    {
        var stage = Directory.CreateDirectory(Path.Combine(root, ".andremu-" + Guid.NewGuid().ToString("N")));
        try
        {
            progress.Report("Connecting to Google for Android command-line tools…");
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            using var response = await client.GetAsync(Archive, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(token);
            await using var zip = new FileStream(Path.Combine(stage.FullName, "tools.zip"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.Asynchronous);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[131072];
            var timer = Stopwatch.StartNew();
            int n;
            while ((n = await source.ReadAsync(buffer, token)) > 0)
            {
                if (zip.Position + n > 256L << 20) throw new InvalidDataException("Command-line tools download too large.");
                hash.AppendData(buffer, 0, n);
                await zip.WriteAsync(buffer.AsMemory(0, n), token);
                if (timer.ElapsedMilliseconds < 250) continue;
                timer.Restart();
                progress.Report(response.Content.Headers.ContentLength is > 0 and var total
                    ? $"Command-line tools • {100L * zip.Position / total}% downloaded"
                    : $"Command-line tools • {zip.Position >> 20} MiB downloaded");
            }
            if (Convert.ToHexString(hash.GetHashAndReset()) != ToolsSha256)
                throw new InvalidDataException("Google command-line tools SHA-256 mismatch. Stopped before extraction.");
            progress.Report("Tools SHA-256 matched. Unpacking…");
            zip.Position = 0;
            await ExtractAsync(zip, stage.FullName, token);
            var ready = Path.Combine(stage.FullName, "cmdline-tools");
            if (!ToolsPresent(ready)) throw new InvalidDataException("Incomplete command-line tools package.");
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(tools)!);
            Directory.Move(ready, tools);
        }
        finally
        {
            try { stage.Delete(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { progress.Report($"Temporary files could not be removed from {stage.FullName}."); }
        }
    }

    internal static async Task ExtractAsync(Stream zip, string stage, CancellationToken token)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > 10_000) throw new InvalidDataException("Too many tool files.");
        long remaining = 1L << 30;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var parts = entry.FullName.TrimEnd('/').Split('/');
            if (parts[0] != "cmdline-tools" || parts.Any(x => x is "" or "." or ".." ||
                    x.EndsWith('.') || x.EndsWith(' ') || x.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || entry.Length > remaining)
                throw new InvalidDataException("Unsafe Android tools archive entry.");
            if (entry.FullName.EndsWith('/')) continue;
            remaining -= entry.Length;
            var target = Path.Combine(stage, Path.Combine(parts));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, token);
            if (entry.Length != output.Position) throw new InvalidDataException("Truncated Android tools archive.");
        }
    }
}
