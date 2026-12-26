using System.Net;
using System.Text.RegularExpressions;

namespace Andremu;

public sealed record Machine
{
    public const string DefaultImage = "system-images;android-37.2;default;x86_64";
    public static readonly string[] Profiles = ["Nano", "Lite", "Balanced", "Turbo", "Custom"];
    public string Id { get; init; } = NewId();
    public string Name { get; init; } = "My Android";
    public string Image { get; init; } = DefaultImage;
    public string Appearance { get; init; } = "";
    public string Profile { get; init; } = "Lite";
    public int Ram { get; init; } = 1536;
    public int Cores { get; init; } = 2;
    public int Width { get; init; } = 720;
    public int Height { get; init; } = 1280;
    public int Dpi { get; init; } = 320;
    public int DiskGb { get; init; } = 6;
    public string Gpu { get; init; } = "auto";
    public bool Audio { get; init; } = true;
    public bool SoftwareCpu { get; init; }
    public string Dns { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Api => Image.Split(';')[1][8..];
    // Smallest guests the SDK emulator started in local tests. It raises lower requests by itself.
    [System.Text.Json.Serialization.JsonIgnore]
    public int ExpectedRam => Math.Max(Ram, int.Parse(Api.Split('.')[0]) switch { >= 37 => 4096, >= 35 => 2560, _ => 2048 });
    public static string NewId() => "am_" + Guid.NewGuid().ToString("N");
    public static string Recommend(long mb) => mb switch { < 3200 => "Nano", < 6500 => "Lite", _ => "Balanced" };
    public Machine Tune(string profile)
    {
        if (profile == "Custom") return this with { Profile = profile };
        var (ram, cpu, w, h, dpi) = profile switch
        {
            "Nano" => (768, 1, 540, 960, 240),
            "Lite" => (1536, 2, 720, 1280, 320),
            "Balanced" => (2048, 2, 900, 1600, 360),
            "Turbo" => (4096, 4, 1080, 1920, 420),
            _ => throw new InvalidDataException("Unknown profile.")
        };
        return this with { Ram = ram, Cores = cpu, Width = w, Height = h, Dpi = dpi, Profile = profile };
    }
    public static bool ValidId(string? id) => id != null && Regex.IsMatch(id, @"\Aam_[0-9a-f]{32}\z");
    public void Validate()
    {
        if (!ValidId(Id) || string.IsNullOrWhiteSpace(Name) || Name.Length > 48 || Name.Any(char.IsControl))
            throw new InvalidDataException("Choose a device name of 1–48 printable characters.");
        if (!Regex.IsMatch(Image, @"\Asystem-images;android-[1-9][0-9](?:\.[0-9]{1,2})?;(default|google_apis|google_apis_playstore);x86_64\z"))
            throw new InvalidDataException("Select an installed x86_64 SDK image.");
        if (Appearance != "" && (Api != "33" || Appearance is not ("Galaxy" or "Minimal"))) throw new InvalidDataException("Choose a supported Android 13 preset.");
        if (!Profiles.Contains(Profile) || Ram is < 512 or > 8192 || Cores is < 1 or > 8 ||
            Width is < 320 or > 3840 || Height is < 320 or > 3840 || Dpi is < 120 or > 640 ||
            DiskGb is < 2 or > 64 || Gpu is not ("auto" or "host" or "software"))
            throw new InvalidDataException("Unsupported device configuration. Check memory, processor, disk and display limits.");
        if (Dns != "" && (!IPAddress.TryParse(Dns, out var address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || address.ToString() != Dns))
            throw new InvalidDataException("Use one IPv4 DNS server or leave it blank for automatic DNS.");
    }
    internal Dictionary<string, string> Hardware() => new()
    {
        ["hw.cpu.ncore"] = Cores.ToString(),
        ["hw.ramSize"] = Ram.ToString(),
        ["hw.lcd.width"] = Width.ToString(),
        ["hw.lcd.height"] = Height.ToString(),
        ["hw.lcd.density"] = Dpi.ToString(),
        ["disk.dataPartition.size"] = $"{DiskGb}G",
        ["hw.screen"] = "multi-touch",
        ["hw.keyboard.lid"] = "no",
        ["hw.keyboard"] = "yes",
        ["hw.gpu.enabled"] = "yes",
        ["hw.gpu.mode"] = Gpu,
        ["hw.audioInput"] = "no",
        ["hw.audioOutput"] = Audio ? "yes" : "no",
        ["hw.camera.front"] = "none",
        ["hw.camera.back"] = "none",
        ["showDeviceFrame"] = "no",
        ["skin.name"] = $"{Width}x{Height}",
        ["skin.path"] = $"{Width}x{Height}",
        ["hw.initialOrientation"] = Width > Height ? "landscape" : "portrait"
    };
}

internal sealed record Preferences
{
    public string SdkRoot { get; init; } = Sdk.Discover();
    public string Theme { get; init; } = "Dark";
    public bool Eco { get; init; }
    public bool BatterySaver { get; init; } = true;
    public bool InstantResume { get; init; }
    public Dictionary<string, string[]> Pins { get; init; } = [];
    public bool Compact { get; init; }
    public int Scale { get; init; } = 100;
    public string? Selected { get; init; }
    public Dictionary<string, string[]> Recent { get; init; } = [];
}
