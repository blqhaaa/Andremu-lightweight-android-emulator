using System.Text.Json;

namespace Andremu;

internal sealed partial class Shell
{
    ApiServer? companion;
    object Describe(Machine m)
    {
        var vm = sessions.GetValueOrDefault(m.Id);
        return new
        {
            m.Id,
            m.Name,
            m.Image,
            m.Api,
            m.Profile,
            m.Ram,
            m.Cores,
            m.Width,
            m.Height,
            m.Dpi,
            m.DiskGb,
            m.Gpu,
            m.Audio,
            m.SoftwareCpu,
            m.Dns,
            m.Appearance,
            State = vm?.State ?? "Stopped",
            Serial = vm?.Serial,
            Active = vm?.Active == true,
            Online = vm?.Ready == true,
            Paused = vm?.Paused == true,
            Graphics = vm?.Graphics,
            BootTime = vm?.BootTime?.TotalSeconds
        };
    }

    internal async Task<ApiServer.PipeResponse> HandleRequest(ApiServer.PipeRequest req)
    {
        try
        {
            var a = req.Args ?? [];
            Machine Resolve(int i) => machines.SingleOrDefault(m => m.Id == a[i].GetString()) ?? throw new InvalidOperationException("Select an existing device.");
            switch (req.Method)
            {
                case "machines.list": return new(machines.Select(Describe).ToArray());
                case "machines.get": return new(Describe(Resolve(0)));
                case "settings.get": return new(prefs);
                case "images.list": return new(Images());
                case "diagnostics":
                    var ram = Host.Ram();
                    return new(new
                    {
                        Report = Report(),
                        SdkProblem = Sdk.Problem(prefs.SdkRoot, current?.Image ?? image),
                        Images = Images(),
                        HostRam = new { ram.Total, ram.Free },
                        HostGpu = Host.Graphics(),
                        Hypervisor = Host.Hypervisor,
                        Firmware = Host.Firmware,
                        LogicalProcessors = Environment.ProcessorCount,
                        Instances = machines.Select(Describe).ToArray(),
                        Warnings = store.Warnings.Distinct().Take(8).ToArray()
                    });
            }
            if (busy || closing || !Enabled) throw new InvalidOperationException("The native window is busy. Finish or cancel the current operation.");
            if (req.Method is "setup.open" or "native.open")
            {
                var target = req.Method == "setup.open" ? "Setup" : a[0].GetString();
                if (target == null || !pages.Contains(target)) throw new ArgumentException("Unknown page.");
                FocusNative();
                if (a.Length > 1 && !string.IsNullOrEmpty(a[1].GetString())) SelectDevice(Resolve(1), target);
                else Navigate(target);
                return new(true);
            }
            busy = true;
            op = new();
            bar.Enabled = sidebar.Enabled = body.Enabled = false;
            cancel.Visible = req.Method == "machines.start";
            try { return new(await Dispatch(req.Method, a)); }
            finally
            {
                busy = false;
                op.Dispose(); op = null;
                cancel.Visible = false;
                bar.Enabled = sidebar.Enabled = body.Enabled = true;
                UpdateState();
                tick.Enabled = sessions.Values.Any(s => s.Active) || page == "Performance";
            }
        }
        catch (Exception ex) { return new(error: ex.Message); }
    }
    void FocusNative()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show(); Activate();
    }
    object[] Images() => Sdk.Images(prefs.SdkRoot).Select(id =>
    {
        var parts = id.Split(';');
        return (object)new { id, Api = parts[1][8..], Flavor = parts[2], Arch = parts[3] };
    }).ToArray();

    async Task<object> Dispatch(string method, JsonElement[] a)
    {
        string TextArg(int i) => a[i].GetString() ?? throw new ArgumentException("Missing argument.");
        bool Ask(string text) { FocusNative(); return Confirm(text); }
        if (method == "settings.set")
        {
            var p = prefs;
            foreach (var pair in a[0].EnumerateObject())
            {
                var v = pair.Value;
                p = pair.Name switch
                {
                    "Theme" when v.GetString() is "Light" or "Dark" or "System" => p with { Theme = v.GetString()! },
                    "Scale" when v.GetInt32() is 90 or 100 or 110 or 125 => p with { Scale = v.GetInt32() },
                    "Compact" => p with { Compact = v.GetBoolean() },
                    "Eco" => p with { Eco = v.GetBoolean() },
                    "BatterySaver" => p with { BatterySaver = v.GetBoolean() },
                    "SdkRoot" when Sdk.ValidRoot(v.GetString()) => p with { SdkRoot = Path.GetFullPath(v.GetString()!) },
                    _ => throw new ArgumentException("Unsupported setting or value.")
                };
            }
            if (p.SdkRoot != prefs.SdkRoot)
            {
                if (sessions.Values.Any(s => s.Active)) throw new InvalidOperationException("Stop all devices first.");
                if (!Ask($"Allow Android tools to run from this SDK folder?\n{p.SdkRoot}")) return false;
            }
            store.Save(p); prefs = p; Rebuild(); return true;
        }
        if (method is "machines.create" or "machines.update")
        {
            var spec = a[0].Deserialize<Machine>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new ArgumentException();
            spec.Validate();
            if (machines.Any(d => d.Id != spec.Id && d.Name.Equals(spec.Name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Use a unique name.");
            if (method == "machines.create") await store.CreateAsync(prefs.SdkRoot, spec, Token);
            else
            {
                var prior = machines.Single(d => d.Id == spec.Id);
                if (spec.Image != prior.Image || spec.DiskGb != prior.DiskGb) throw new InvalidOperationException("Disk and image cannot be changed in place.");
                store.Update(spec);
            }
            SelectDevice(spec, "Home");
            return Describe(spec);
        }
        if (!method.StartsWith("machines.", StringComparison.Ordinal) && !method.StartsWith("guest.", StringComparison.Ordinal))
            throw new NotSupportedException("Unsupported companion method.");
        var id = TextArg(0);
        var device = machines.Single(m => m.Id == id);
        if (current != device) SelectDevice(device, "Home");
        switch (method)
        {
            case "machines.start":
                var mode = TextArg(1);
                if (mode is not ("quick" or "cold" or "safe")) throw new ArgumentException("Unsupported boot mode.");
                await Boot(mode);
                return Online;
            case "machines.stop":
                if (!Active) return false;
                var kind = TextArg(1);
                if (kind is not ("force" or "stop" or "power")) throw new ArgumentException("Unknown shutdown mode.");
                if (kind == "force") FocusNative();
                await Stop(kind == "force", kind == "power"); return !Active;
            case "machines.pause":
                if (!Active) return false;
                await Vm!.PauseAsync(a[1].GetBoolean()); Navigate("Home"); return true;
            case "machines.apps": return await Android.PackagesAsync(a.Length > 1 && a[1].GetBoolean());
            case "machines.delete":
                if (Active) throw new InvalidOperationException("Stop the device first.");
                if (!Ask($"Delete {device.Name}, every snapshot and all Android app data permanently?")) return false;
                await RemoveDevice(device);
                return true;
            case "machines.install":
                if (!Online) throw new InvalidOperationException("Start Android first.");
                FocusNative();
                using (var f = new OpenFileDialog { Multiselect = true, Filter = "APK or split APK set|*.apk" })
                {
                    if (f.ShowDialog(this) != DialogResult.OK) return false;
                    await Android.InstallAsync(f.FileNames); packages = []; return true;
                }
            case "machines.launch": await Launch(TextArg(1)); return true;
            case "machines.snapshots":
                if (!Online) throw new InvalidOperationException("Start Android first.");
                if (a.Length == 1) return await Vm!.SnapshotsAsync();
                var action = TextArg(1);
                if (action == "load" && !Ask("Restore this snapshot and discard newer device state?")) return false;
                if (action == "delete" && !Ask("Delete this snapshot permanently?")) return false;
                await Vm!.SnapshotAsync(action, TextArg(2)); snapshots = []; packages = []; return true;
            case "machines.screenshot":
            case "machines.export":
                bool png = method == "machines.screenshot";
                FocusNative();
                using (var save = new SaveFileDialog { Filter = png ? "PNG image|*.png" : "ANDREMU backup|*.andremu" })
                {
                    if (save.ShowDialog(this) != DialogResult.OK) return false;
                    if (png) await Android.ScreenshotAsync(save.FileName);
                    else await Task.Run(() => store.ExportAsync(prefs.SdkRoot, device, save.FileName, Token));
                    return save.FileName;
                }
            case "guest.key": await Android.KeyAsync(a[1].GetInt32()); return true;
            case "guest.rotate": await Android.RotateAsync(); return true;
            case "guest.uninstall":
                var package = TextArg(1);
                if (!Guest.IsPackage(package)) throw new ArgumentException("Invalid package.");
                if (!Ask($"Uninstall {package} from {device.Name} and delete its local data?")) return false;
                await Android.UninstallAsync(package); packages = []; return true;
            default: throw new NotSupportedException("Unsupported companion method.");
        }
    }
}
