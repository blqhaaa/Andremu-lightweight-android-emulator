using System.Drawing.Imaging;
using System.Drawing.Drawing2D;

namespace Andremu;

internal sealed partial class Shell
{
    void StudioPage()
    {
        Banner("ANDROID    /    STUDIO", "Capture your screen");
        if (!Online)
        {
            Hint("Start or resume Android to enable capture. The desktop and FPS overlay stay out of the frame.");
            Row(Btn(current == null ? "Set up Android" : "Go to Home", () => Navigate(current == null ? "Setup" : "Home"),true));
        }
        else Hint("Desktop windows and the FPS overlay stay out of the frame.");
        Section("Still image");
        Row(Work("Copy screenshot", CopyFrame, true, Online), Work("Save PNG", SaveFrame, false, Online));
        Section("Screen recording");
        var duration = Choose(["5","10","20"],"10",U(80));
        duration.AccessibleName = "Clip duration in seconds";
        Row(duration, Txt("seconds"), Work("Record MP4", () => RecordClip(int.Parse(duration.Text)), true, Online));
        Hint("Recording starts after you choose a file. Keep the device orientation fixed. Requires Android screenrecord. Audio is excluded.");
        Section("Contact sheet");
        Hint("Capture four moments in a single PNG. Use the Android window between shots to document a bug or show a walkthrough.");
        var gap = Choose(["1","3","5"],"3",U(80));
        gap.AccessibleName = "Seconds between shots";
        Row(gap, Txt("seconds between shots"), Btn("Capture sequence", () => Run(() => Sequence(int.Parse(gap.Text)),true),true,Online));
    }

    string? Destination(string name, string ext)
    {
        using var f = new SaveFileDialog { Filter = $"{ext.ToUpperInvariant()}|*.{ext}", DefaultExt = ext,
            FileName = $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}.{ext}" };
        if (f.ShowDialog(this) != DialogResult.OK) return null;
        if (!f.FileName.EndsWith("." + ext,StringComparison.OrdinalIgnoreCase)) throw new IOException("Choose a ." + ext + " file.");
        return f.FileName;
    }
    async Task SaveFrame()
    {
        if (Destination("Android","png") is string file) await Android.ScreenshotAsync(file);
    }
    async Task CopyFrame()
    {
        using var frame = await Android.CaptureMapAsync();
        Clipboard.SetImage(frame);
        Say("Copied the Android screenshot to your clipboard.");
    }
    async Task RecordClip(int seconds)
    {
        if (Destination("Clip","mp4") is not string file) return;
        Say($"Recording {seconds} seconds of Android video. Switch to the player.");
        await Studio.Record(Vm!.AdbAsync, seconds, file);
        Say("Saved " + file);
    }
    async Task Sequence(int seconds)
    {
        if (Destination("Sequence","png") is not string file) return;
        using var sheet = new Bitmap(1920,1440);
        using (var g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(17,17,17));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using var font = new Font("Segoe UI",18,FontStyle.Bold);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i=0;i<4;i++)
            {
                if (i>0) await Task.Delay(seconds*1000, Token);
                Say($"Capturing frame {i+1} of 4");
                using var frame = await Android.CaptureMapAsync();
                Token.ThrowIfCancellationRequested();
                int x = i%2*960, y = i/2*720;
                g.DrawImage(frame, Studio.Fit(frame.Size,new Rectangle(x+16,y+16,928,642)));
                g.DrawString($"0{i+1}     +{timer.Elapsed.TotalSeconds:F1} s",font,Brushes.White,x+24,y+670);
            }
        }
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { sheet.Save(temp,ImageFormat.Png); File.Move(temp,file,true); }
        finally { File.Delete(temp); }
        Say("Saved " + file);
    }
}

internal static class Studio
{
    internal static Rectangle Fit(Size source, Rectangle box)
    {
        double ratio = Math.Min((double)box.Width/source.Width,(double)box.Height/source.Height);
        int w = Math.Max(1,(int)(source.Width*ratio)), h = Math.Max(1,(int)(source.Height*ratio));
        return new Rectangle(box.X+(box.Width-w)/2,box.Y+(box.Height-h)/2,w,h);
    }

    internal static async Task Record(Func<string[],Task<string>> adb, int seconds, string file)
    {
        if (seconds is not (5 or 10 or 20)) throw new ArgumentOutOfRangeException(nameof(seconds));
        string id = Guid.NewGuid().ToString("N");
        string remote = "/sdcard/andremu-" + id + ".mp4", temp = file + "." + id + ".tmp";
        bool saved = false;
        try
        {
            await adb(["shell","screenrecord","--time-limit",seconds.ToString(),"--bit-rate","6000000",remote]);
            await adb(["pull",remote,temp]);
            using (var stream = File.OpenRead(temp))
            {
                var header = new byte[12];
                if (stream.Length < 32 || stream.Read(header) != 12 || !header.AsSpan(4,4).SequenceEqual("ftyp"u8))
                    throw new IOException("Android did not produce an MP4. Try a smaller display size.");
            }
            File.Move(temp,file,true);
            saved = true;
        }
        finally
        {
            File.Delete(temp);
            try { await adb(["shell","rm","-f",remote]); }
            catch (Exception ex) when (saved) { throw new IOException("Clip saved. Remove the Android copy manually at " + remote,ex); }
            catch { /* Preserve the original recording error. */ }
        }
    }
}
