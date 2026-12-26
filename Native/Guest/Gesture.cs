using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Andremu;

/// <summary>Normalized screen coordinates. A held tap is a same-point swipe.</summary>
internal sealed record Gesture(Keys Key, float X, float Y, float EndX, float EndY, int Duration)
{
    public static bool Allowed(Keys key) => key is >= Keys.A and <= Keys.Z
        or >= Keys.D0 and <= Keys.D9 or >= Keys.Left and <= Keys.Down or Keys.Space;

    public static Rectangle Fit(Size bounds, Size screen)
    {
        if (bounds.Width < 1 || bounds.Height < 1 || screen.Width < 1 || screen.Height < 1)
            return Rectangle.Empty;
        double scale = Math.Min((double)bounds.Width / screen.Width, (double)bounds.Height / screen.Height);
        int w = Math.Max(1, (int)Math.Round(screen.Width * scale));
        int h = Math.Max(1, (int)Math.Round(screen.Height * scale));
        return new Rectangle((bounds.Width - w) / 2, (bounds.Height - h) / 2, w, h);
    }

    public static PointF? Normalize(Rectangle view, Point p) => view.Contains(p)
        ? new PointF((float)(p.X - view.X) / Math.Max(1, view.Width - 1),
                     (float)(p.Y - view.Y) / Math.Max(1, view.Height - 1)) : null;

    public static Point Pixel(Rectangle rect, float x, float y) =>
        new(rect.X + (int)Math.Round(x * (rect.Width - 1)), rect.Y + (int)Math.Round(y * (rect.Height - 1)));

    public Gesture Validate()
    {
        static bool Valid(float f) => f is >= 0 and <= 1;
        if (!Allowed(Key) || !Valid(X) || !Valid(Y) || !Valid(EndX) || !Valid(EndY)
            || Duration is < 0 or > 3000)
            throw new InvalidDataException("This profile has an invalid key, coordinate or duration.");
        return this;
    }

    public string[] Command(Size screen)
    {
        Validate();
        if (screen.Width < 1 || screen.Height < 1) throw new ArgumentOutOfRangeException(nameof(screen));
        var rect = new Rectangle(Point.Empty, screen);
        var a = Pixel(rect, X, Y);
        var b = Pixel(rect, EndX, EndY);
        return Duration == 0 ? ["shell", "input", "tap", a.X.ToString(), a.Y.ToString()]
            : ["shell", "input", "swipe", a.X.ToString(), a.Y.ToString(), b.X.ToString(), b.Y.ToString(), Duration.ToString()];
    }

    public override string ToString() => $"{Key}    " +
        (Duration == 0 ? "Tap" : X == EndX && Y == EndY ? $"Hold {Duration} ms" : $"Swipe {Duration} ms");
}

internal static class KeymapStore
{
    public static string Profile(string directory, string package, Size screen)
    {
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(package)));
        return Path.Combine(directory, "bindings", id + (screen.Width > screen.Height ? "-wide" : "-tall") + ".json");
    }

    public static Dictionary<Keys, Gesture> Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 64 * 1024) throw new InvalidDataException("Profiles are limited to 64 KiB.");
        var values = JsonSerializer.Deserialize<Gesture?[]>(stream) ?? throw new InvalidDataException("Empty profile.");
        var result = new Dictionary<Keys, Gesture>();
        foreach (var binding in values)
            if (binding is null || !result.TryAdd(binding.Key, binding.Validate()))
                throw new InvalidDataException("Missing or repeated key binding.");
        return result;
    }

    public static void Save(string path, IEnumerable<Gesture> values)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(values.Select(x => x.Validate())));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
