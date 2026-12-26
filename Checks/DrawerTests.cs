namespace Andremu;

public static class DrawerTests
{
    public static void Run()
    {
        string reply = "3 activities found:\r\n  com.test/.Main\r\ncom.test/.Alias\n" +
            "org.second/org.second.Act\nbad;token/.Bad";
        if (!Drawer.Packages(reply).SequenceEqual(["com.test", "org.second"]) ||
            Drawer.Packages("No activities found").Length != 0)
            throw new Exception("Launcher component parsing failed.");
        try { DrawerIcon.Script("org.bad;exit"); throw new Exception("Invalid package accepted."); }
        catch (ArgumentException) { }
        try { Drawer.Packages("Unknown command"); throw new Exception("Unsupported query went unnoticed."); }
        catch (InvalidDataException) { }
        if (DrawerIcon.Decode("garbage", 42) != null || DrawerIcon.Decode(new string('A', 370001), 42) != null)
            throw new Exception("Invalid launcher image accepted.");
        using var sample = new Bitmap(72, 72);
        using var bytes = new MemoryStream();
        sample.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        using var image = DrawerIcon.Decode(Convert.ToBase64String(bytes.ToArray()), 42);
        if (image?.Size != new Size(42, 42)) throw new Exception("Failed to load raster artwork.");
    }
}
