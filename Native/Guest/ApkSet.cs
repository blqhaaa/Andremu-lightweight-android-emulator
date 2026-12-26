using System.Buffers.Binary;
using System.IO.Compression;

namespace Andremu;

/// <summary>Metadata preflight only. Android's package manager checks signatures,
/// features, SDK and split consistency and makes the final installation decision.</summary>
internal sealed record ApkSet(string[] Paths, HashSet<string> Abis)
{
    public static ApkSet Inspect(string[] files)
    {
        if (files.Length is 0 or > 128)
            throw new ArgumentException("Choose one APK or up to 128 related split APKs.");
        var paths = files.Select(Path.GetFullPath).ToArray();
        if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            throw new ArgumentException("The same APK was selected twice.");
        if (paths.Sum(x => x.Length + 3L) > 30_000)
            throw new ArgumentException("The APK paths are too long. Move them to a shorter directory.");

        var abis = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            if (!path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use .apk files. Extract a matching base and split set before installing.");
            using var stream = File.OpenRead(path);
            CheckDirectorySize(stream);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.GetEntry("AndroidManifest.xml") is not { Length: > 0 })
                throw new InvalidDataException($"{Path.GetFileName(path)} has no AndroidManifest.xml.");
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName;
                if (!name.StartsWith("lib/", StringComparison.Ordinal) ||
                    !name.EndsWith(".so", StringComparison.Ordinal)) continue;
                int slash = name.IndexOf('/', 4);
                if (slash is > 4 and <= 36 && name.IndexOf('/', slash + 1) < 0)
                    abis.Add(name[4..slash]);
            }
        }
        return new ApkSet(paths, abis);
    }

    // APKs use a classic ZIP directory. Bound the metadata read before asking
    // ZipArchive to materialize entries. Never decompress APK contents on the host.
    static void CheckDirectorySize(FileStream stream)
    {
        const int endRecord = 22;
        var tail = new byte[Math.Min(stream.Length, ushort.MaxValue + endRecord)];
        stream.Position = stream.Length - tail.Length;
        stream.ReadExactly(tail);
        for (int i = tail.Length - endRecord; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) != 0x06054b50) continue;
            if (BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) != tail.Length - i - endRecord) break;
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 12));
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 16));
            if (size > 16 * 1024 * 1024 || (long)offset + size != stream.Length - tail.Length + i)
                throw new InvalidDataException("Invalid or oversized APK metadata. Use a standard signed APK.");
            stream.Position = 0;
            return;
        }
        throw new InvalidDataException("Invalid or incomplete APK. Select the original signed file.");
    }

    public void CheckAbi(string available)
    {
        var supported = available.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (supported.Length > 0 && !Abis.Overlaps(supported))
            throw new InvalidOperationException($"APK libraries ({string.Join(", ", Abis)}) do not match " +
                $"this device ({string.Join(", ", supported)}). Choose a compatible build or a universal APK.");
    }

    public static string Explain(string result)
    {
        string hint = result switch
        {
            _ when result.Contains("NO_MATCHING_ABIS") || result.Contains("CPU_ABI_INCOMPATIBLE")
                => "Native code is incompatible. Choose a build for this guest's CPU.",
            _ when result.Contains("INSUFFICIENT_STORAGE") => "Free space inside Android and try again.",
            _ when result.Contains("OLDER_SDK") => "Use a newer Android image or an older app release.",
            _ when result.Contains("DEPRECATED_SDK_VERSION") => "Use a newer release of this app.",
            _ when result.Contains("UPDATE_INCOMPATIBLE") || result.Contains("INCONSISTENT_CERTIFICATES")
                => "App signatures differ. Obtain an update signed by the original publisher.",
            _ when result.Contains("VERSION_DOWNGRADE") => "Use the same or a newer app version.",
            _ when result.Contains("MISSING_SPLIT") => "Select the base APK and all matching splits together.",
            _ when result.Contains("MISSING_SHARED_LIBRARY") || result.Contains("MISSING_FEATURE")
                => "This Android image lacks a required library or hardware feature.",
            _ when result.Contains("PARSE_FAILED") || result.Contains("INVALID_APK")
                => "Check that the APK is intact and signed and all splits belong to the same build.",
            _ when result.Contains("TEST_ONLY") => "Use a distributable build instead of a test-only package.",
            _ => "Android did not confirm installation."
        };
        return hint + Environment.NewLine + result.Trim();
    }
}
