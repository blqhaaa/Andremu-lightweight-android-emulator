namespace Andremu;

// Android framework renderer samples. SurfaceView or Vulkan games may bypass HWUI.
internal record FrameReport(int Count, double MedianMs, double P95Ms, double P99Ms, double? CompletionsPerSecond, double[] HistoryMs)
{
    internal static FrameReport Parse(string text)
    {
        int flags = -1, intended = -1, completed = -1;
        var frames = new SortedDictionary<long, double>();
        foreach (var row in text.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (row.StartsWith("---")) { flags = -1; continue; }
            var parts = row.Split(',', StringSplitOptions.TrimEntries);
            if (parts[0] == "Flags")
            {
                flags = 0;
                intended = Array.IndexOf(parts, "IntendedVsync");
                completed = Array.IndexOf(parts, "FrameCompleted");
                continue;
            }
            if (flags < 0 || intended < 0 || completed < 0 || parts.Length <= Math.Max(intended, completed) ||
               parts[flags] != "0" || !long.TryParse(parts[intended], out var start) ||
               !long.TryParse(parts[completed], out var end) || start <= 0 || end <= start || end == long.MaxValue) continue;
            frames[end] = (end - start) / 1e6;
        }
        if (frames.Count == 0) throw new InvalidDataException("No completed Android UI frames. Interact with the app first. Some games bypass Android framework rendering.");
        var ordered = frames.Values.Order().ToArray();
        double P(double fraction) => ordered[(int)Math.Ceiling(ordered.Length * fraction) - 1];
        return new(frames.Count, P(.5), P(.95), P(.99), frames.Count > 1 ? (frames.Count - 1) * 1e9 / (frames.Keys.Last() - frames.Keys.First()) : null, frames.Values.ToArray());
    }
}
