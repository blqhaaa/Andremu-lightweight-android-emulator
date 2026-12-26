using System.Text.RegularExpressions;

namespace Andremu;

/// <summary>Local SDK discovery is read-only. Only InstallAsync contacts a repository.</summary>
public static partial class Sdk
{
    const string DefaultImage = "system-images;android-37.2;default;x86_64";
    static readonly Regex ImageId = new(@"\Asystem-images;android-[1-9][0-9](?:\.[0-9]{1,2})?;(default|google_apis|google_apis_playstore);x86_64\z",
        RegexOptions.CultureInvariant);

    public static string Discover()
    {
        string usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk");
        string?[] paths = [Environment.GetEnvironmentVariable("ANDROID_HOME"),
            Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"), usual];
        foreach (var path in paths)
            if (ValidRoot(path) && (Directory.Exists(Path.Combine(path!, "cmdline-tools")) ||
                File.Exists(Path.Combine(path!, "emulator", "emulator.exe"))))
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path!));
        return usual;
    }

    // Android's Windows command-line launchers are batch files. Do not allow cmd
    // metacharacters, environment expansion, alternate data streams, or UNC roots.
    internal static bool ValidRoot(string? path)
    {
        if (path is not { Length: > 3 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('\\' or '/') || path.Any(char.IsControl) ||
            path.AsSpan(2).IndexOfAny(":\"&|<>^%!;?*") >= 0) return false;
        try { return Path.GetFullPath(path).Length > 3; }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return false; }
    }

    static IEnumerable<string> Children(string path)
    {
        try
        {
            return Directory.GetDirectories(path, "*", new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = true
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    static bool Present(string file)
    {
        try { return new FileInfo(file) is { Exists: true, Length: > 0 }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static bool ToolsPresent(string dir) =>
        Present(Path.Combine(dir, "bin", "sdkmanager.bat")) &&
        Present(Path.Combine(dir, "bin", "avdmanager.bat")) &&
        Directory.Exists(Path.Combine(dir, "lib"));

    static string ToolsDirectory(string root)
    {
        var tools = Path.Combine(root, "cmdline-tools");
        var latest = Path.Combine(tools, "latest");
        if (ToolsPresent(latest)) return latest;
        return Children(tools)
            .Where(dir => Version.TryParse(Path.GetFileName(dir), out _))
            .OrderByDescending(dir => Version.Parse(Path.GetFileName(dir)))
            .FirstOrDefault(ToolsPresent) ?? latest;
    }

    public static string AvdManager(string root) =>
        Path.Combine(ToolsDirectory(root), "bin", "avdmanager.bat");

    static bool JavaPresent()
    {
        var home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(home))
            return Present(Path.Combine(home.Trim('"'), "bin", "java.exe"));
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
            .Any(dir => Path.IsPathFullyQualified(dir.Trim('"')) &&
                Present(Path.Combine(dir.Trim('"'), "java.exe")));
    }

    static string ImageDirectory(string root, string image)
    {
        if (!ImageId.IsMatch(image)) throw new ArgumentException("Choose a supported Android x86_64 system image.");
        return Path.Combine(root, Path.Combine(image.Split(';')));
    }

    static bool ImagePresent(string root, string image)
    {
        var dir = ImageDirectory(root, image);
        return Present(Path.Combine(dir, "system.img")) && Present(Path.Combine(dir, "ramdisk.img"))
            && (Present(Path.Combine(dir, "kernel-ranchu")) || Present(Path.Combine(dir, "kernel-ranchu-64"))
                || Present(Path.Combine(dir, "kernel-qemu")))
            && (Present(Path.Combine(dir, "source.properties")) || Present(Path.Combine(dir, "package.xml")));
    }

    public static string[] Images(string root)
    {
        if (!ValidRoot(root)) return [];
        return Children(Path.Combine(root, "system-images"))
            .SelectMany(api => Children(api).Select(flavor =>
                $"system-images;{Path.GetFileName(api)};{Path.GetFileName(flavor)};x86_64"))
            .Where(id => ImageId.IsMatch(id) && ImagePresent(root, id))
            .OrderByDescending(id => Version.Parse(id.Split(';')[1][8..] + ".0")).ToArray();
    }

    static IEnumerable<string> Missing(string root, string image)
    {
        if (!Present(Path.Combine(root, "platform-tools", "adb.exe"))) yield return "platform-tools";
        if (!Present(Path.Combine(root, "emulator", "emulator.exe"))) yield return "emulator";
        if (!ImagePresent(root, image)) yield return image;
    }

    const string PathError = @"Choose an absolute local SDK folder without shell characters, e.g. C:\Android\Sdk.";
    const string JavaError = "Install a 64-bit JDK 17+ (21 recommended) and set JAVA_HOME or PATH, then restart ANDREMU.";

    public static string? Problem(string root, string image)
    {
        if (!ValidRoot(root)) return PathError;
        if (string.IsNullOrEmpty(image) || !ImageId.IsMatch(image))
            return $"Choose an x86_64 phone image, e.g. {DefaultImage}.";
        if (!JavaPresent()) return JavaError;
        if (!ToolsPresent(ToolsDirectory(root))) return "Android command-line tools missing. Install the SDK or choose an existing SDK folder.";
        var absent = Missing(root, image).ToArray();
        return absent.Length == 0 ? null : "Install or repair " + string.Join(", ", absent) + " in this SDK.";
    }

    /// <summary>Run on the UI context for license callbacks. Never installs unrelated updates.</summary>
    public static async Task InstallAsync(string root, string image, IProgress<string> progress,
        CancellationToken token, Func<string, Task<bool>> acceptLicense)
    {
        token.ThrowIfCancellationRequested();
        if (!ValidRoot(root)) throw new ArgumentException(PathError);
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _ = ImageDirectory(root, image);
        if (!JavaPresent()) throw new InvalidOperationException(JavaError);
        var packages = Missing(root, image).ToArray();
        bool newImage = packages.Contains(image);
        if (newImage && image.Split(';')[2] != "default")
            throw new InvalidOperationException("This installer downloads default AOSP images only. For other variants, use Android SDK Manager.");
        var tools = ToolsDirectory(root);
        bool bootstrap = !ToolsPresent(tools);
        if (bootstrap && Directory.Exists(tools))
            throw new IOException("Incomplete cmdline-tools\\latest. Repair it using Android SDK Manager or choose an empty SDK folder.");
        long gib = (newImage ? 6 : 0) + (packages.Contains("emulator") ? 2 : 0) + (bootstrap ? 1 : 0);
        if (new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < gib << 30)
            throw new IOException($"Free at least {gib} GiB on the SDK drive for installation and unpacking.");
        Directory.CreateDirectory(root);
        using var guard = new FileStream(Path.Combine(root, ".andremu-install.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromHours(2));
        try
        {
            if (bootstrap)
            {
                const string terms = "Google Android SDK License Agreement\r\n\r\n" +
                    "Read the terms at https://developer.android.com/studio/terms before continuing.\r\n\r\n" +
                    "Do you agree to those terms and want to download Android command-line tools from Google?";
                if (!await acceptLicense(terms).WaitAsync(timeout.Token))
                    throw new OperationCanceledException("SDK agreement declined. No download started.");
                var bootstrapPath = Path.Combine(root, "cmdline-tools", "19.0");
                await Task.Run(() => BootstrapAsync(root, bootstrapPath, progress, timeout.Token), timeout.Token);
                progress.Report("Installing current stable SDK tools for Android 17.");
                await InstallPackagesAsync(root, bootstrapPath, ["cmdline-tools;latest"], progress, timeout.Token, acceptLicense);
                if (!ToolsPresent(tools)) throw new IOException("Install current SDK command-line tools under cmdline-tools/latest and retry.");
            }
            if (packages.Length > 0)
                await InstallPackagesAsync(root, tools, packages, progress, timeout.Token, acceptLicense);
            if (Problem(root, image) is { } problem) throw new IOException(problem);
            var outcome = await Task.Run(() => CheckFilesAsync(root, image, newImage, progress, timeout.Token), timeout.Token);
            progress.Report(outcome);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new TimeoutException("SDK setup timed out. Check your connection and retry.", ex);
        }
    }
}

