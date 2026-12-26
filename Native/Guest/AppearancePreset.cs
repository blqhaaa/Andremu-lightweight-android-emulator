namespace Andremu;

internal static class AppearancePreset
{
    internal static bool Pending(string marker,string style) =>
        style.Length != 0 && (!File.Exists(marker) || File.ReadAllText(marker)!=style);

    internal static async Task Apply(string name, Func<string[],Task<string>> adb)
    {
        if (name is not ("Galaxy" or "Minimal")) throw new ArgumentException("Unknown style.");
        bool galaxy = name == "Galaxy";
        async Task Send(params string[] args)
        {
            var reply = await adb(args);
            if (reply.Contains("error",StringComparison.OrdinalIgnoreCase) || reply.Contains("Exception") || reply.Contains("Unknown command"))
                throw new IOException(reply);
        }
        await Send("shell","cmd","uimode","night",galaxy?"no":"yes");
        await Send("shell","settings","put","system","font_scale",galaxy?"1.1":"1.0");
        await Send("shell","settings","put","system","status_bar_show_battery_percent",galaxy?"1":"0");
        await Send("shell","cmd","overlay","enable-exclusive","--category",
            "com.android.internal.systemui.navbar."+(galaxy?"threebutton":"gestural"));
    }
}
