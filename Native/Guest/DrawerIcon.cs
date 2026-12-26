using System.Buffers.Binary;

namespace Andremu;

internal static class DrawerIcon
{
    // Only the validated package enters a shell command. The guest supplies its
    // own APK path. Keep that path quoted and never copy or unpack an APK on Windows.
    internal static string Script(string package)
    {
        if (!Guest.IsPackage(package)) throw new ArgumentException("Invalid package.");
        return "command -v unzip >/dev/null || { echo UNAVAILABLE; exit 0; }; " +
            "apk=$(pm path " + package + " | sed -n '1s/^package://p'); " +
            "case \"$apk\" in /*.apk) ;; *) exit 0 ;; esac; " +
            "entry=$(unzip -l \"$apk\" 2>/dev/null | " +
            "grep -Eo 'res/(mipmap|drawable)(-[a-zA-Z0-9-]+)?/ic_launcher[.]png$' | head -n 1); " +
            "[ -n \"$entry\" ] || exit 0; " +
            "unzip -p \"$apk\" \"$entry\" 2>/dev/null | head -c 262145 | base64";
    }

    internal static Bitmap? Decode(string encoded, int side)
    {
        if (encoded.Length is < 44 or > 370000 || side is < 1 or > 512) return null;
        try
        {
            byte[] data = Convert.FromBase64String(encoded);
            if (data.Length is < 33 or > 262144 || data[0] != 0x89 ||
                !data.AsSpan(1, 7).SequenceEqual("PNG\r\n\x1a\n"u8) ||
                !data.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return null;
            int width = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16));
            int height = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20));
            if (width is < 1 or > 512 || width != height) return null;
            using var stream = new MemoryStream(data);
            using var image = Image.FromStream(stream, false, true);
            return new Bitmap(image, side, side);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        { return null; }
    }
}
