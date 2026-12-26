using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace Andremu;

internal static class Program
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("Failed: " + name);
    }
    static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    [STAThread]
    static void Main(string[] args)
    {
        if (RuntimeTests.IsFixture()) return;
        if (args.Length > 0 && args[0] == "--core") { CoreTests.Live(args[1..]).GetAwaiter().GetResult(); return; }
        if (args.Length > 0 && args[0] == "--live") { Live.Run(args[1..]).GetAwaiter().GetResult(); return; }
        string temp = Directory.CreateTempSubdirectory("Andremu-").FullName;
        try
        {
            Core(temp);
            Console.WriteLine("PASS  configuration, storage, archive, governor and telemetry");
            CoreTests.Run(temp); DeviceTests.Run(); SetupTests.Run(); Console.WriteLine("PASS  SDK setup");
            GuestTests.Run(); Console.WriteLine("PASS  guest commands, input and APK inspection");
            RuntimeTests.Run(); Console.WriteLine("PASS  runtime lifecycle and command fixtures");
            DrawerTests.Run(); PlayerTests.Run(); StudioChecks(temp);
            Ui(temp, args.FirstOrDefault());
            Console.WriteLine("PASS  desktop navigation, preferences, setup and layout");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void StudioChecks(string dir)
    {
        Check(Shell.Matches("Open    Studio", "STU op") && !Shell.Matches("Open Studio", "stop"), "search");
        Check(Studio.Fit(new Size(100,200),new Rectangle(10,5,100,100)) == new Rectangle(35,5,50,100), "portrait");
        var target = Path.Combine(dir,"clip.mp4");
        File.WriteAllText(target,"keep");
        var calls = new List<string[]>();
        bool valid = false;
        Task<string> Adb(string[] args)
        {
            calls.Add(args);
            if (args[0] == "pull")
            {
                var data = new byte[64];
                if (valid) "ftyp"u8.CopyTo(data.AsSpan(4));
                File.WriteAllBytes(args[2],data);
            }
            return Task.FromResult("");
        }
        void Clip(int seconds) => Studio.Record(Adb,seconds,target).GetAwaiter().GetResult();
        Reject<ArgumentOutOfRangeException>(() => Clip(900));
        Check(calls.Count == 0,"duration whitelist");
        Reject<IOException>(() => Clip(5));
        Check(File.ReadAllText(target) == "keep" && calls.Last()[1] == "rm","failed recording cleanup");
        valid = true;
        Clip(10);
        Check(calls[^3][3] == "10" && calls[^2][1] == calls[^1][3] && new FileInfo(target).Length == 64,"clip transfer");
        Console.WriteLine("PASS  quick actions, contact sheet geometry and recording lifecycle");
    }

    static void Core(string temp)
    {
        var marker=Path.Combine(temp,"appearance.applied");
        Check(!AppearancePreset.Pending(marker,""),"existing device untouched");
        Store.Write(marker,"Galaxy");
        Check(!AppearancePreset.Pending(marker,"Galaxy") && AppearancePreset.Pending(marker,"Minimal"),"switch existing interface");
        var m = new Machine();
        foreach(var style in new[]{"Galaxy","Minimal"})
        {
            (m with {Image="system-images;android-33;default;x86_64", Appearance=style}).Validate();
            var sent=new List<string>();
            AppearancePreset.Apply(style,args=>{sent.Add(string.Join(" ",args));return Task.FromResult("");}).GetAwaiter().GetResult();
            Check(sent.Count==4 && sent[0].EndsWith(style=="Galaxy"?"no":"yes") && sent[3].EndsWith(style=="Galaxy"?"threebutton":"gestural"),"preset commands");
        }
        Reject<InvalidDataException>(()=>(m with {Appearance="Galaxy"}).Validate());
        Check(m.Api == "37.2","Android 17 minor SDK");
        (m with {Image="system-images;android-35;default;x86_64"}).Validate();
        Reject<InvalidDataException>(()=>(m with {Image="system-images;android-37x2;default;x86_64"}).Validate());
        var report = FrameReport.Parse("Flags,IntendedVsync,Vsync,FrameCompleted,\n0,100,120,1000100,\n1,200,300,3000100,\n0,1000100,1000300,4000100,");
        Check(report.Count == 2 && report.P95Ms == 3 && report.MedianMs == 1, "frame timing");
        Reject<InvalidDataException>(() => FrameReport.Parse("no frames"));
        Check(JsonSerializer.Serialize(new { value = 1 }, Store.Json).Contains("value"), "telemetry properties");
        foreach (var profile in Machine.Profiles) m.Tune(profile).Validate();
        Check(Machine.Recommend(2048) == "Nano" && Machine.Recommend(4096) == "Lite", "low memory profiles");
        Check(m.Tune("Nano").ExpectedRam == 4096 && (m with { Ram = 8192 }).ExpectedRam == 8192
            && (m.Tune("Nano") with { Image = "system-images;android-35;default;x86_64" }).ExpectedRam == 2560, "emulator memory floor");
        foreach (var bad in new[]{m with{Id="../x"},m with{Cores=0},m with{Ram=8193},m with{Image="x&y"},
            m with{Dns="127.0.0.1 & x"},m with{Name="\n"},m with{Gpu="unknown"}}) Reject<InvalidDataException>(bad.Validate);
        var s = new Store(temp);
        var p = s.Load() with { Eco = true };
        s.Save(p);
        Check(s.Load().Eco, "reload");
        File.WriteAllText(Path.Combine(temp, "settings.json"), "{");
        Check(!s.Load().Eco && s.Warnings.Count == 1, "restore defaults");
        Directory.CreateDirectory(s.Folder(m));
        File.WriteAllText(s.Config(m), "hw.ramSize = 1000\nabi.type=x86_64\n");
        s.Update(m);
        Check(s.Machines().Single() == m, "round trip");
        string config = File.ReadAllText(s.Config(m));
        Check(config.Contains("hw.ramSize=1536") && !config.Contains("1000") && config.Contains("abi.type"), "config edits");
        using (s.Exclusive(m)) Reject<IOException>(() => s.Delete(m));
        Reject<IOException>(() => Store.CheckSpace(s.Home, long.MaxValue));
        var input = new MemoryStream([1, 2, 3]);
        Reject<InvalidDataException>(() => Store.CopyAsync(input, Stream.Null, 2, default).GetAwaiter().GetResult());
        var path = Path.Combine(temp, "archive.zip");
        File.WriteAllBytes(Path.Combine(s.Folder(m), "userdata-qemu.img"), [1, 2, 3, 4, 5]);
        s.ExportAsync(temp, m, path, default).GetAwaiter().GetResult();
        using (var z = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            Check(z.GetEntry("userdata-qemu.img")!.Length == 5, "raw export");
            z.CreateEntry("../traversal");
        }
        Reject<InvalidDataException>(() => s.ImportAsync(temp, path, default).GetAwaiter().GetResult());
        s.Delete(m);
        Check(s.Machines().Count == 0 && !Directory.Exists(s.Folder(m)), "deletion");
        Governor g = new();
        var now = DateTime.UtcNow;
        Check(g.Evaluate(420, false, false, now), "pressure");
        for (int i = 1; i <= 4; i++) Check(g.Evaluate(900, false, false, now.AddSeconds(i * 3)), "cooldown");
        Check(!g.Evaluate(950, false, false, now.AddSeconds(16)), "release");
        Check(g.Evaluate(950, false, true, now.AddSeconds(32)), "battery");
        using var proc = Process.GetCurrentProcess();
        Check(Host.Read(proc).WorkingSet > 0 && Host.Ram().Total > 0, "measurements");
        Check(Host.Usage(temp).Logical > 0, "usage");
    }

    static IEnumerable<Control> Tree(Control top)
    {
        foreach (Control item in top.Controls)
        {
            yield return item;
            foreach (var sub in Tree(item)) yield return sub;
        }
    }
    static void Ui(string dir, string? capture)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException); Application.EnableVisualStyles();
        var store = new Store(dir);
        store.Save(new Preferences { SdkRoot = Path.Combine(dir, "MissingSdk"), Theme = "Light" });
        using var shell = new Shell(store, []);
        shell.ThrowOnFailure = true; shell.ShowInTaskbar = false;
        shell.StartPosition = FormStartPosition.Manual;
        shell.Location = new Point(-10000, -10000);
        shell.Show();
        Application.DoEvents();
        void Act(string label)
        {
            Console.WriteLine("UI  " + label); var b = Tree(shell).OfType<Button>().FirstOrDefault(x => x.Text == label && x.Enabled && x.Visible);
            Check(b != null, label);
            b!.PerformClick();
            Application.DoEvents();
        }
        void Capture(string name)
        {
            if (capture == null) return;
            Directory.CreateDirectory(capture);
            using var bmp = new Bitmap(shell.Width, shell.Height);
            shell.DrawToBitmap(bmp, shell.ClientRectangle);
            bmp.Save(Path.Combine(capture, name + ".png"));
        }
        Capture("setup"); BridgeTests.Run(shell);
        foreach (var title in new[] { "Home", "Instances", "Apps", "Player", "Snapshots", "Performance", "Setup", "Settings", "Diagnostics" })
            Act(title);
        Act("Settings");
        var theme = Tree(shell).OfType<ComboBox>().Single(x => x.AccessibleName == "Color theme");
        theme.SelectedItem = "Dark";
        Act("Save preferences");
        Check(store.Load().Theme == "Dark", "theme saved");
        Capture("dark");
        Act("Studio"); Capture("studio");
        shell.Size = shell.MinimumSize;
        Act("Studio"); Capture("studio-small");
        Check(!Tree(shell).OfType<Button>().Single(b=>b.Text == "Record MP4").Enabled,"offline studio");
        Act("Setup"); Capture("small");
        Check(Tree(shell).OfType<Button>().Single(x => x.Text == "Configure device").Enabled == false, "missing SDK");
        shell.Close();
    }
}



