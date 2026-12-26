namespace Andremu;

internal static class DeviceTests
{
    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("Andremu-devices-");
        var java = Environment.GetEnvironmentVariable("JAVA_HOME");
        try
        {
            string sdk = Path.Combine(temp.FullName, "SDK root");
            var bin = Directory.CreateDirectory(Path.Combine(sdk, "cmdline-tools", "latest", "bin")).FullName;
            Directory.CreateDirectory(Path.Combine(bin, "..", "lib"));
            File.WriteAllText(Path.Combine(bin, "java.exe"), "fixture");
            Environment.SetEnvironmentVariable("JAVA_HOME", Path.GetDirectoryName(bin));
            foreach (string path in new[] { "platform-tools/adb.exe", "emulator/emulator.exe", "cmdline-tools/latest/bin/sdkmanager.bat" })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(sdk, path))!);
                File.WriteAllText(Path.Combine(sdk, path), "fixture");
            }
            var m = new Machine { Name = "Not a shell command & guest", Ram = 1024 };
            var dir = Directory.CreateDirectory(Path.Combine(sdk, Machine.DefaultImage.Replace(';', '\\'))).FullName;
            foreach (string file in new[] { "system.img", "kernel-ranchu", "ramdisk.img", "source.properties" }) File.WriteAllText(Path.Combine(dir, file), "fixture");
            File.WriteAllText(Path.Combine(bin, "avdmanager.bat"), "@echo off\r\n" +
                "if not \"%~1\"==\"create\" exit /b 4\r\nif not \"%~6\"==\"" + Machine.DefaultImage + "\" exit /b 5\r\n" +
                "mkdir \"%~8\"\r\n(echo path=%~8&echo target=android-0)>\"%ANDROID_AVD_HOME%\\%~4.ini\"\r\n" +
                "echo abi.type=x86_64>\"%~8\\config.ini\"\r\nexit /b 0\r\n");
            var store = new Store(Path.Combine(temp.FullName, "data root"));
            store.Load();
            using (var gone = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 7")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!)
            {
                gone.WaitForExit();
                Store.Answer(gone, "no").GetAwaiter().GetResult();
                if (gone.ExitCode != 7) throw new Exception("Early tool exit was not preserved.");
            }
            using var deadline = new CancellationTokenSource(20000);
            store.CreateAsync(sdk, m, deadline.Token).GetAwaiter().GetResult();
            if (store.Machines().Single() != m) throw new Exception("Created device differs from specification.");
            var link = Path.Combine(store.Home, m.Id + ".ini");
            void Target(string stage)
            {
                var lines = File.ReadAllLines(link);
                if (lines.Count(l => l.StartsWith("target")) != 1 || !lines.Contains("target=android-37.2") || !lines.Contains("path=" + store.Folder(m)))
                    throw new Exception("Wrong Android target after " + stage + ".");
            }
            Target("creation");
            File.WriteAllText(link, "avd.ini.encoding=UTF-8\r\npath=" + store.Folder(m) + "\r\ntarget=android-0\r\n");
            store.Update(m);
            Target("repair");
            var disk = Path.Combine(store.Folder(m), "userdata-qemu.img");
            byte[] expected = [1, 2, 3, 4, 0, 9, 1, 7, 5];
            File.WriteAllBytes(disk, expected);
            var archive = Path.Combine(temp.FullName, "archive.andremu");
            store.ExportAsync(sdk, m, archive, deadline.Token).GetAwaiter().GetResult();
            var copy = store.ImportAsync(sdk, archive, deadline.Token).GetAwaiter().GetResult();
            if (copy.Id == m.Id || !File.ReadAllBytes(Path.Combine(store.Folder(copy), "userdata-qemu.img")).SequenceEqual(expected))
                throw new Exception("Archive round trip failed.");
            store.Delete(copy);
            if (!File.Exists(disk)) throw new Exception("Deleting a clone changed the original.");
            Console.WriteLine("PASS  avdmanager argument fixture and independent raw disk round trip");
        }
        finally
        {
            Environment.SetEnvironmentVariable("JAVA_HOME", java);
            temp.Delete(true);
        }
    }
}
