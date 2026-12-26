using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Andremu;

/// <summary>Guest operations bound to one managed emulator session.</summary>
public sealed class Guest
{
    readonly Func<string[], Task<string>> adb;
    readonly Func<Task<byte[]>> capture;

    public Guest(Session session) : this(session.AdbAsync, session.CaptureAsync) { }

    internal Guest(Func<string[], Task<string>> adb, Func<Task<byte[]>> capture)
    {
        this.adb = adb;
        this.capture = capture;
    }

    // adb shell concatenates its arguments on the device. Only fixed tokens, validated
    // package identifiers and formatted integers are used for shell commands here.
    public static bool IsPackage(string? value) => value is { Length: > 0 and <= 255 }
        && Regex.IsMatch(value, @"\A[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)*\z");

    static string Package(string value) => IsPackage(value) ? value
        : throw new ArgumentException("Invalid Android package name.");

    internal static string[] Lines(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public async Task<string[]> PackagesAsync(bool includeSystem = false)
    {
        string reply = await adb(includeSystem ? ["shell", "pm", "list", "packages"]
            : ["shell", "pm", "list", "packages", "-3"]);
        Check(reply);
        return Lines(reply).Where(x => x.StartsWith("package:", StringComparison.Ordinal))
            .Select(x => x[8..]).Where(IsPackage).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<string> InstallAsync(params string[] files)
    {
        var bundle = await Task.Run(() => ApkSet.Inspect(files));
        if (bundle.Abis.Count > 0)
            bundle.CheckAbi(await adb(["shell", "getprop", "ro.product.cpu.abilist"]));

        string result;
        try
        {
            result = await adb([bundle.Paths.Length > 1 ? "install-multiple" : "install",
                "-r", .. bundle.Paths]);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(ApkSet.Explain(ex.Message), ex);
        }
        if (!Lines(result).Contains("Success"))
            throw new InvalidOperationException(ApkSet.Explain(result));
        return result.Trim();
    }

    public async Task<string> LaunchAsync(string package)
    {
        string result = await adb(["shell", "am", "start", "-W", "-a", "android.intent.action.MAIN",
            "-c", "android.intent.category.LAUNCHER", "-p", Package(package)]);
        Check(result);
        if (!Lines(result).Any(x => Regex.IsMatch(x, @"^Status:\s*ok$")))
            throw new InvalidOperationException("Android did not confirm the launch. Check for a launcher activity. " + result.Trim());
        return result.Trim();
    }

    public async Task SettingsAsync(string package) =>
        Check(await adb(["shell", "am", "start", "-a", "android.settings.APPLICATION_DETAILS_SETTINGS",
            "-d", "package:" + Package(package)]));

    public async Task<string> DetailsAsync(string package)
    {
        string reply = await adb(["shell", "dumpsys", "package", Package(package)]);
        Check(reply);
        string[] fields = ["versionName=", "versionCode=", "minSdk=", "targetSdk=",
            "firstInstallTime=", "lastUpdateTime=", "installerPackageName=", "primaryCpuAbi=",
            "secondaryCpuAbi=", "splits=", "requested permissions:", "android.permission."];
        var data = Lines(reply).Where(x => fields.Any(f => x.StartsWith(f, StringComparison.Ordinal)))
            .Distinct().Take(80).ToArray();
        return data.Length == 0 ? "Package details unavailable. Refresh the application list."
            : string.Join(Environment.NewLine, data);
    }

    public async Task UninstallAsync(string package) =>
        Check(await adb(["uninstall", Package(package)]), requireSuccess: true);

    public async Task ClearAsync(string package) =>
        Check(await adb(["shell", "pm", "clear", Package(package)]), requireSuccess: true);

    public async Task<string> PushAsync(string localFile)
    {
        string path = Path.GetFullPath(localFile);
        if (!File.Exists(path)) throw new FileNotFoundException("Choose a local file.");
        string name = Regex.Replace(Path.GetFileName(path), "[^A-Za-z0-9_.-]", "_");
        if (name.Length > 180) name = name[^180..];
        string destination = $"/sdcard/Download/{Guid.NewGuid():N}-{name}";
        Check(await adb(["push", path, destination]));
        return destination;
    }

    public async Task KeyAsync(int code)
    {
        if (code is < 0 or > 999) throw new ArgumentOutOfRangeException(nameof(code));
        Check(await adb(["shell", "input", "keyevent", code.ToString(CultureInfo.InvariantCulture)]));
    }

    public async Task RotateAsync() => Check(await adb(["emu", "rotate"]));

    static void Check(string result, bool requireSuccess = false)
    {
        string[] lines = Lines(result);
        if ((requireSuccess && !lines.Contains("Success")) ||
            lines.Any(x => Regex.IsMatch(x, @"^(?:Error\b|Failure\b|Failed\b|Exception\b|KO\b|SecurityException\b)", RegexOptions.IgnoreCase)))
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result)
                ? "No confirmation from Android." : result.Trim());
    }

    async Task<byte[]> CapturePngAsync()
    {
        byte[] bytes = await capture();
        if (bytes.Length < 33 || bytes[0] != 0x89 || !bytes.AsSpan(1, 7).SequenceEqual("PNG\r\n\x1a\n"u8) ||
            !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Android returned an invalid screenshot.");
        int width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16));
        int height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20));
        if (width is < 1 or > 8192 || height is < 1 or > 8192 || (long)width * height > 16_777_216)
            throw new InvalidDataException("Capture exceeds the 16 megapixel limit.");
        return bytes;
    }

    public async Task ScreenshotAsync(string destination)
    {
        string path = Path.GetFullPath(destination);
        if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Save the screenshot as a PNG file.");
        byte[] data = await CapturePngAsync();
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, data);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    internal async Task<Bitmap> CaptureMapAsync()
    {
        using var stream = new MemoryStream(await CapturePngAsync());
        using var image = Image.FromStream(stream, false, true);
        return new Bitmap(image);
    }

    internal async Task SendGestureAsync(Gesture binding, Size display) =>
        Check(await adb(binding.Command(display)));

    public async Task ShowKeymapAsync(IWin32Window owner, string package, string dataDirectory)
    {
        Package(package);
        using var screen = await CaptureMapAsync();
        using var editor = new KeymapEditor(this, package, dataDirectory, screen);
        editor.ShowDialog(owner);
    }
}
