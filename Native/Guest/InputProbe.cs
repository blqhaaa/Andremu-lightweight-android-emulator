using System.Text.RegularExpressions;

namespace Andremu;

/// <summary>Checks whether Android accepts injected input. Sends only KEYCODE_UNKNOWN,
/// which apps ignore. This cannot verify mouse input in the emulator window.</summary>
internal static class InputProbe
{
    internal static async Task<string> RunAsync(Func<string[], Task<string>> adb)
    {
        try
        {
            var reply = await adb(["shell", "input", "keyevent", "0"]);
            if (Regex.IsMatch(reply, @"^\s*(?:Error|Exception|Failure|Killed|java\.)", RegexOptions.IgnoreCase | RegexOptions.Multiline))
                return "Android rejected the test key. " + Shorten(reply);
            return Describe(await adb(["shell", "dumpsys", "input"]));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or InvalidDataException)
        {
            return "Input check failed. " + Shorten(ex.Message);
        }
    }

    internal static string Describe(string dump)
    {
        bool? Flag(string name)
        {
            var match = Regex.Match(dump, name + @":\s*(true|false|1|0)\b", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value.ToLowerInvariant() is "true" or "1" : null;
        }
        if (Flag("DispatchFrozen") == true) return "Android input dispatch is frozen. Try Wake screen, then Restart in Safe boot.";
        if (Flag("DispatchEnabled") == false) return "Android input dispatch is disabled. Try Wake screen, then check again.";
        return Flag("DispatchEnabled") == true
            ? "Android accepts input. If the emulator window ignores clicks, try Direct control."
            : "Android accepted the test key but did not report its dispatch state.";
    }

    static string Shorten(string text)
    {
        text = text.Trim();
        return text[..Math.Min(text.Length, 300)];
    }
}
