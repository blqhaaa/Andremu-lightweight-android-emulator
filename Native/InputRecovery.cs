namespace Andremu;

internal sealed partial class Shell
{
    async Task ProbeInput(string lead, bool show = false)
    {
        var session = Vm!;
        session.InputNote = await InputProbe.RunAsync(args => session.AdbAsync(Token, args));
        Say(lead + " " + session.InputNote);
        if (show) Readout(lead, session.InputNote);
    }

    async Task DirectControl()
    {
        var image = await Android.CaptureMapAsync();
        using var form = new DirectControlForm(Android, image, paper.GetBrightness() < .5f);
        form.ShowDialog(this);
    }

    async Task RestartSafe()
    {
        if (!Confirm("Close Android and restart in Safe boot? App data is kept, but unsaved work may be lost.\n\n" +
            "Safe boot does not update the Quick Boot state. Choose Cold boot next time, because resuming an older state can discard newer changes.")) return;
        await StopWithProgress([Vm!], false, false);
        packages = []; snapshots = [];
        await Boot("safe");
    }
}
