using System.IO.Compression;

namespace Andremu;

public static class GuestTests
{
    static void Require(bool ok, string description)
    {
        if (!ok) throw new Exception("Guest assertion failed: " + description);
    }

    static async Task Reject<T>(Func<Task> operation, string text = "") where T : Exception
    {
        try { await operation(); }
        catch (T ex) when (ex.Message.Contains(text)) { return; }
        throw new Exception("Expected " + typeof(T).Name + " " + text);
    }

    public static void Run()
    {
        string directory = Directory.CreateTempSubdirectory("andremu-guest-").FullName;
        try { Task.Run(() => VerifyAsync(directory)).GetAwaiter().GetResult(); }
        finally { Directory.Delete(directory, recursive: true); }
    }

    // Archive metadata fixtures are deliberately unsigned. No device is involved.
    static void WriteApk(string file, string? abi = null)
    {
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        using (var stream = archive.CreateEntry("AndroidManifest.xml").Open()) stream.WriteByte(1);
        if (abi != null) archive.CreateEntry($"lib/{abi}/libsample.so");
    }

    static async Task VerifyAsync(string directory)
    {
        var commands = new List<string[]>();
        string output = "";
        byte[] image = [];
        var guest = new Guest(args =>
        {
            commands.Add(args);
            return Task.FromResult(args.Contains("getprop") ? "x86_64,x86" : output);
        }, () => Task.FromResult(image));

        foreach (var invalid in new[] { "", "-p", "a..b", "a;rm", "a\n", "$(id)", "a b", "a/../b" })
            await Reject<ArgumentException>(() => guest.LaunchAsync(invalid));
        Require(commands.Count == 0, "No invalid package reaches the shell");
        output = "package:org.beta\r\npackage:com.alpha\npackage:bad;id\npackage:com.alpha";
        Require((await guest.PackagesAsync()).SequenceEqual(["com.alpha", "org.beta"])
            && commands.Last().Last() == "-3", "Enumerate only third-party packages");
        await guest.PackagesAsync(true);
        Require(!commands.Last().Contains("-3"), "Include system packages on request");
        output = "Status: ok\nTotalTime: 105\nComplete";
        await guest.LaunchAsync("org.beta");
        Require(commands.Last().Contains("-W") && commands.Last().Last() == "org.beta", "Wait for launch");
        output = "Status: timeout";
        await Reject<InvalidOperationException>(() => guest.LaunchAsync("org.beta"));
        output = "Failed";
        await Reject<InvalidOperationException>(() => guest.ClearAsync("org.beta"));
        await Reject<InvalidOperationException>(() => guest.UninstallAsync("org.beta"));

        string apk = Path.Combine(directory, "base file.apk");
        string split = Path.Combine(directory, "split.apk");
        string arm = Path.Combine(directory, "arm.apk");
        string invalidApk = Path.Combine(directory, "missing.apk");
        WriteApk(apk);
        WriteApk(split, "x86_64");
        WriteApk(arm, "arm64-v8a");
        File.WriteAllText(invalidApk, "incomplete");
        await Reject<InvalidDataException>(() => guest.InstallAsync(invalidApk));
        await Reject<InvalidOperationException>(() => guest.InstallAsync(arm), "arm64-v8a");
        await Reject<ArgumentException>(() => guest.InstallAsync(apk, apk));
        Require(!commands.Any(x => x[0].StartsWith("install")), "Invalid or unsupported APK blocked");
        output = "Performing Streamed Install\nSuccess";
        await guest.InstallAsync(apk);
        Require(commands.Last().SequenceEqual(["install", "-r", apk]), "Single APK argument handling");
        await guest.InstallAsync(apk, split);
        Require(commands.Last().SequenceEqual(["install-multiple", "-r", apk, split]), "Atomic split install");
        output = "Failure [INSTALL_FAILED_UPDATE_INCOMPATIBLE]";
        await Reject<InvalidOperationException>(() => guest.InstallAsync(apk), "signatures");
        output = "Failure [INSTALL_FAILED_INSUFFICIENT_STORAGE]";
        await Reject<InvalidOperationException>(() => guest.InstallAsync(apk), "Free space");
        output = "Success";
        string path = await guest.PushAsync(apk);
        Require(path.StartsWith("/sdcard/Download/") && commands.Last().SequenceEqual(["push", apk, path]),
            "Push targets only guest downloads");

        string capture = Path.Combine(directory, "screen.png");
        await Reject<InvalidDataException>(() => guest.ScreenshotAsync(capture));
        Require(!File.Exists(capture), "Bad capture never written");
        using (var bitmap = new Bitmap(72, 128))
        using (var buffer = new MemoryStream())
        {
            bitmap.Save(buffer, System.Drawing.Imaging.ImageFormat.Png);
            image = buffer.ToArray();
        }
        await guest.ScreenshotAsync(capture);
        Require(File.ReadAllBytes(capture).SequenceEqual(image), "PNG preserved");
        using var snapshot = await guest.CaptureMapAsync();
        Require(snapshot.Size == new Size(72, 128), "Capture dimensions");

        var view = Gesture.Fit(new Size(500, 300), new Size(100, 200));
        Require(view == new Rectangle(175, 0, 150, 300), "Aspect fit");
        Require(Gesture.Normalize(view, new Point(174, 0)) == null, "Reject letterbox");
        Require(Gesture.Normalize(view, new Point(324, 299)) == new PointF(1, 1), "Corner mapping");
        var swipe = new Gesture(Keys.W, 0, 0, 1, 1, 180);
        await guest.SendGestureAsync(swipe, new Size(1920, 1080));
        Require(commands.Last().SequenceEqual(["shell", "input", "swipe", "0", "0", "1919", "1079", "180"]),
            "Swipe never out of bounds");
        var tap = DirectControlForm.FromDrag(view, new Point(200, 100), new Point(201, 101), 90, new Size(4, 4));
        Require(tap is { Duration: 0 } && tap.X == tap.EndX, "Small movement is a tap");
        await guest.SendGestureAsync(tap!, new Size(1080, 1920));
        Require(commands.Last()[2] == "tap", "Direct tap command");
        Require(DirectControlForm.FromDrag(view, new Point(200, 100), new Point(200, 200), 9000, new Size(4, 4)) is { Duration: 3000 }, "Drag is a bounded swipe");
        Require(DirectControlForm.FromDrag(view, new Point(200, 100), new Point(10, 100), 90, new Size(4, 4)) == null, "Ignore letterbox release");
        Require(InputProbe.Describe("DispatchEnabled: true\n DispatchFrozen: false").StartsWith("Android accepts"), "Input enabled");
        Require(InputProbe.Describe("DispatchEnabled: 1\n DispatchFrozen: 1").Contains("frozen"), "Input frozen");
        Require(InputProbe.Describe("DispatchEnabled: false").Contains("disabled"), "Input disabled");
        Require(InputProbe.Describe("").Contains("did not report"), "Unknown input state");
        Require((await InputProbe.RunAsync(_ => throw new TimeoutException("late"))).Contains("late"), "Probe failure does not fail boot");
        await Reject<OperationCanceledException>(() => InputProbe.RunAsync(_ => throw new OperationCanceledException()));
        string profile = KeymapStore.Profile(directory, "org.beta", snapshot.Size);
        Require(profile != KeymapStore.Profile(directory, "org.beta", new Size(128, 72)), "Separate orientation");
        KeymapStore.Save(profile, [swipe]);
        Require(KeymapStore.Load(profile)[Keys.W] == swipe, "Round-trip per-package profile");
        await Reject<InvalidDataException>(() => Task.Run(() => KeymapStore.Save(profile, [swipe with { X = 2 }])));
        Require(KeymapStore.Load(profile)[Keys.W] == swipe, "Reject invalid coordinates without losing old profile");
    }
}
