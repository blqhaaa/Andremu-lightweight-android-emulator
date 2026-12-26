namespace Andremu;

// A hidden Android screen still draws. ANDREMU turns it off and restores it before anything needs it.
public sealed partial class Session
{
    // Leaves the screen alone when it is already on, so an open lock screen or app is not disturbed.
    internal const string WakeScript = "dumpsys power | grep -q 'mWakefulness=Awake' || { input keyevent 224; wm dismiss-keyguard; }";
    private volatile bool asleep;
    private long hiddenSince, frontSince;
    private int resting;

    public bool Resting => asleep;

    private void Touch()
    {
        var now = Environment.TickCount64;
        Volatile.Write(ref hiddenSince, now);
        Volatile.Write(ref frontSince, now);
    }

    /// <summary>Called about once a second. Mode 0 never rests, 1 rests while minimized, 2 also when left in the background.</summary>
    internal void Watch(int mode)
    {
        if (!Ready || Volatile.Read(ref resting) != 0) return;
        Core.Window window;
        try { window = Process is { HasExited: false } p ? Core.Look(p.Id) : Core.Window.None; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return; }
        var now = Environment.TickCount64;
        if (window != Core.Window.Hidden) Volatile.Write(ref hiddenSince, now);
        if (window is Core.Window.Front or Core.Window.None) Volatile.Write(ref frontSince, now);
        var action = Core.Decide(mode, window, asleep, now - Volatile.Read(ref hiddenSince), now - Volatile.Read(ref frontSince));
        if (action != Core.Rest.Stay && Interlocked.Exchange(ref resting, 1) == 0) _ = ChangeScreenAsync(action == Core.Rest.Sleep);
    }

    private async Task ChangeScreenAsync(bool sleep)
    {
        try
        {
            // Resting is optional, so it never waits behind a user's command.
            if (sleep) { if (!gate.Wait(0)) return; }
            else await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!Ready || disposed || asleep == sleep) return;
                using var operation = new CancellationTokenSource();
                activeOp = operation;
                if (sleep)
                {
                    asleep = true; // Set first. A lost reply must still be followed by a wake.
                    await CallAsync(10, operation.Token, "shell", "input", "keyevent", "223").ConfigureAwait(false);
                    Write("Android screen turned off while its window is unused.");
                }
                else await WakeAsync(operation.Token).ConfigureAwait(false);
            }
            finally { activeOp = null; gate.Release(); }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or OperationCanceledException
                                    or ObjectDisposedException or System.ComponentModel.Win32Exception)
        {
            if (ex is not OperationCanceledException) Write("Screen rest was interrupted. " + ex.Message);
            await Task.Delay(3000).ConfigureAwait(false); // Do not flood a guest that is not answering.
        }
        finally { Volatile.Write(ref resting, 0); }
    }

    // The caller holds the gate.
    private async Task WakeAsync(CancellationToken token)
    {
        await CallAsync(10, token, "shell", WakeScript).ConfigureAwait(false);
        asleep = false;
        Touch();
    }

    // Puts recent files on the virtual disk, so clearing the fast start save later cannot lose them.
    private async Task FlushAsync()
    {
        try { await CallAsync(15, default, "shell", "sync").ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        { Write("Could not flush Android files before closing. " + ex.Message); }
    }

    // The emulator may have been saved or left with its screen off.
    private async Task TryWakeAsync(CancellationToken token)
    {
        try { await WakeAsync(token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        { Write("Could not turn the Android screen on. " + ex.Message); }
    }
}
