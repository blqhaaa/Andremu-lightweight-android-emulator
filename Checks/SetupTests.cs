using System.IO.Compression;

namespace Andremu;

internal static class SetupTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception($"SDK check failed ({detail})");
    }

    static void Reject<T>(Func<Task> run) where T : Exception
    {
        try { run().GetAwaiter().GetResult(); }
        catch (T) { return; }
        throw new Exception($"Expected setup failure: {typeof(T).Name}");
    }

    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("SdkChecks-");
        var root = Path.Combine(temp.FullName, "Android SDK");
        var progress = new Progress<string>();
        const string image = "system-images;android-37.2;default;x86_64";
        var java = Environment.GetEnvironmentVariable("JAVA_HOME");
        var previousContext = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            foreach (var bad in new[] { "relative", @"\\host\share", @"C:\foo&bar", @"C:\x%y", @"C:\dir:ads" })
                Check(Sdk.Problem(bad, image) != null && Sdk.Images(bad).Length == 0, "root validation");
            Check(Sdk.Problem(root, image + "&echo bad") != null, "package validation");
            Check(Sdk.Images(root).Length == 0, "absent SDK");
            var bin = Path.Combine(root, "cmdline-tools", "19.0", "bin");
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(bin, "java.exe"), "fixture");
            Environment.SetEnvironmentVariable("JAVA_HOME", Path.GetDirectoryName(bin));
            var manager = Path.Combine(bin, "sdkmanager.bat");
            Directory.CreateDirectory(Path.Combine(root, "platform-tools"));
            File.WriteAllText(Path.Combine(root, "platform-tools", "adb.exe"), "fixture");
            var dir = Path.Combine(root, Path.Combine(image.Split(';')));
            Directory.CreateDirectory(dir);
            foreach (var name in new[] { "kernel-ranchu", "system.img", "source.properties" })
                File.WriteAllText(Path.Combine(dir, name), "fixture");
            Check(Sdk.Images(root).Length == 0, "partial image");
            File.WriteAllText(Path.Combine(dir, "ramdisk.img"), "fixture");
            Check(Sdk.Images(root).Single() == image, "discover x86_64");
            Reject<ArgumentException>(() => Sdk.InstallAsync(root, image + "%", progress, default, _ => Task.FromResult(false)));
            Reject<OperationCanceledException>(() => Sdk.InstallAsync(root, image, progress, new CancellationToken(true), _ => Task.FromResult(false)));

            // Fixture addresses the SDK command interface only. No real repository or license involved.
            Directory.CreateDirectory(Path.Combine(bin, "..", "lib"));
            File.WriteAllText(Path.Combine(bin, "avdmanager.bat"), "fixture");
            File.WriteAllText(manager, "@echo off\r\necho fixture terms\r\nset /p accepted=Accept? (y/N): \r\n" +
                "if not \"%accepted%\"==\"y\" exit /b 3\r\nmkdir \"%ANDROID_HOME%\\emulator\"\r\n" +
                "echo fixture>\"%ANDROID_HOME%\\emulator\\emulator.exe\"\r\nexit /b 0\r\n");
            Check(Sdk.AvdManager(root) == Path.Combine(bin, "avdmanager.bat"), "versioned tool discovery");
            Check(Sdk.Problem(root, image)?.Contains("emulator") == true, "missing emulator");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Reject<OperationCanceledException>(() => Sdk.InstallAsync(root, image, progress, timeout.Token, _ => Task.FromResult(false)));
            Check(!timeout.IsCancellationRequested && Sdk.Problem(root, image) != null, "license decline");
            Sdk.InstallAsync(root, image, progress, timeout.Token, terms => Task.FromResult(terms.Contains("fixture terms"))).GetAwaiter().GetResult();
            Check(Sdk.Problem(root, image) == null, "license gate");
            Check(Sdk.VerifyAsync(root, image, progress, default).GetAwaiter().GetResult().Contains("unverified"), "no prior digest");
            Sdk.CheckFilesAsync(root, image, true, progress, default).GetAwaiter().GetResult();
            Check(Sdk.VerifyAsync(root, image, progress, default).GetAwaiter().GetResult().Contains("match"), "digest baseline");
            File.AppendAllText(Path.Combine(dir, "system.img"), "corruption");
            Reject<InvalidDataException>(() => Sdk.VerifyAsync(root, image, progress, default));

            foreach (var unsafePath in new[] { "cmdline-tools/../../bad", @"cmdline-tools/a\b", "etc/out", "cmdline-tools/tool:ads" })
            {
                using var buffer = new MemoryStream();
                using (var z = new ZipArchive(buffer, ZipArchiveMode.Create, true)) z.CreateEntry(unsafePath);
                buffer.Position = 0;
                Reject<InvalidDataException>(() => Sdk.ExtractAsync(buffer, root, default));
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
            Environment.SetEnvironmentVariable("JAVA_HOME", java);
            temp.Delete(true);
        }
    }
}
