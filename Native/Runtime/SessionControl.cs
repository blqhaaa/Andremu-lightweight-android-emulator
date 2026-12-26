using System.Diagnostics;

namespace Andremu;

public sealed partial class Session
{
    private ProcessStartInfo Adb(params string[] args)
    {
        if (runtime?.IsAlive != true || lease == null)
            throw new InvalidOperationException("The selected emulator is not running.");
        if (args.Length == 0 || args[0].StartsWith('-'))
            throw new ArgumentException("Expected an ADB command, not a global option.");
        return SdkCommand.Prepare(root, "adb", ["-s", Serial, .. args]);
    }

    private async Task<string> CallAsync(int seconds, CancellationToken token, params string[] args)
    {
        var result = await SdkCommand.TextAsync(Adb(args), seconds, token).ConfigureAwait(false);
        if (args[0] == "emu" && result.Split('\n').Any(x => x.TrimStart().StartsWith("KO", StringComparison.Ordinal)))
            throw new InvalidOperationException(result);
        return result;
    }

    private async Task VerifyIdentityAsync(CancellationToken token)
    {
        var result = await CallAsync(5, token, "emu", "avd", "name").ConfigureAwait(false);
        if (result.Length == 0) throw new IOException("The emulator console has not reported its name yet.");
        if (!result.Split('\n', StringSplitOptions.TrimEntries).Contains(machine.Id, StringComparer.Ordinal))
            throw new InvalidDataException("Unable to confirm the virtual device identity. Check for a console port conflict.");
        identityVerified = true;
    }

    private async Task<T> WithGuestAsync<T>(Func<CancellationToken, Task<T>> command,
                                            CancellationToken token = default, bool allowPaused = false)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!Ready && !(Paused && allowPaused))
                throw new InvalidOperationException("Start or resume Android first.");
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
            activeOp = operation;
            if (asleep && Ready) await TryWakeAsync(operation.Token).ConfigureAwait(false);
            var result = await command(operation.Token).ConfigureAwait(false);
            Touch();
            return result;
        }
        finally { activeOp = null; gate.Release(); }
    }

    public Task<string> AdbAsync(params string[] args) => AdbAsync(default, args);

    public Task<string> AdbAsync(CancellationToken token, params string[] args)
    {
        if (args.FirstOrDefault() is not ("shell" or "install" or "install-multiple" or "uninstall" or "push" or "pull" or "emu" or "get-state"))
            throw new ArgumentException("Only instance-specific ADB commands are supported.");
        var timeout = args.FirstOrDefault() is "install" or "install-multiple" or "uninstall" or "push" or "pull" ? 300 : 30;
        return WithGuestAsync(ct => CallAsync(timeout, ct, args), token);
    }

    public Task<byte[]> CaptureAsync() =>
        WithGuestAsync(ct => SdkCommand.RunAsync(Adb("exec-out", "screencap", "-p"), 30, ct, 48 << 20));

    public Task PauseAsync(bool pause) => WithGuestAsync(async ct =>
    {
        if (Paused == pause) return false;
        await VerifyIdentityAsync(ct).ConfigureAwait(false);
        await CallAsync(15, ct, "emu", "avd", pause ? "stop" : "start").ConfigureAwait(false);
        state = pause ? "Paused" : "Running";
        Write(state);
        return true;
    }, allowPaused: true);

    public Task PowerOffAsync() => WithGuestAsync(async ct =>
    {
        var running = runtime!;
        await VerifyIdentityAsync(ct).ConfigureAwait(false);
        Write("Requesting shutdown through Android.");
        try { await CallAsync(15, ct, "shell", "reboot", "-p").ConfigureAwait(false); }
        catch (InvalidOperationException)
        {
            // Some guests disconnect ADB before the client receives an exit code.
            if (await Task.WhenAny(running.Exit, Task.Delay(5000, ct)).ConfigureAwait(false) != running.Exit) throw;
        }
        state = "Powering off";
        try { await running.Exit.WaitAsync(TimeSpan.FromSeconds(90), ct).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            throw new TimeoutException("Android did not power off. Check the emulator window or use normal Stop.");
        }
        Release("Stopped");
        Write("Android powered off.");
        return true;
    });

    private async Task<string[]> ListSnapshotsAsync(CancellationToken ct)
    {
        var text = await CallAsync(30, ct, "emu", "avd", "snapshot", "list").ConfigureAwait(false);
        return new SnapshotGuard(root, home, machine, Graphics).Names(text);
    }

    public Task<string[]> SnapshotsAsync() => WithGuestAsync(ListSnapshotsAsync);

    public Task SnapshotAsync(string action, string name) => WithGuestAsync(async ct =>
    {
        if (action is not ("save" or "load" or "delete") || !EmulatorPolicy.ValidSnapshot(name))
            throw new ArgumentException("Use a snapshot name with 1–64 letters, digits, underscores or dashes. The Quick Boot name is reserved.");
        await VerifyIdentityAsync(ct).ConfigureAwait(false);
        var existing = await ListSnapshotsAsync(ct).ConfigureAwait(false);
        if (action == "save" && existing.Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new IOException("That snapshot already exists. Choose a new name.");
        if (action != "save" && !existing.Contains(name, StringComparer.Ordinal))
            throw new IOException("That snapshot is unavailable. Refresh the list.");
        var guard = new SnapshotGuard(root, home, machine, Graphics);
        if (action == "load") guard.Validate(name);
        if (action == "save") guard.Begin(name);
        var clock = Stopwatch.StartNew();
        await CallAsync(180, ct, "emu", "avd", "snapshot", action, name).ConfigureAwait(false);
        if (action == "load")
        {
            state = "Restoring";
            try { await WaitUntilReadyAsync(ct).ConfigureAwait(false); }
            catch { state = "Restore incomplete"; throw; }
            state = "Running";
        }
        else
        {
            var updated = await ListSnapshotsAsync(ct).ConfigureAwait(false);
            if (updated.Contains(name) != (action == "save"))
                throw new IOException("The emulator did not confirm the snapshot change. Check disk space and refresh the list.");
            if (action == "save") guard.Complete(name);
            else guard.Remove(name);
        }
        Write($"Snapshot {action} completed in {clock.Elapsed.TotalSeconds:F2} s.");
        return true;
    });

    public async Task StopAsync(bool force)
    {
        CancelOperation();
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var running = runtime;
            if (running == null) return;
            if (!running.Exit.IsCompleted)
            {
                if (force)
                {
                    Write("Force stop requested.");
                    running.Force();
                }
                else
                {
                    if (Paused)
                    {
                        await VerifyIdentityAsync(default).ConfigureAwait(false);
                        await CallAsync(10, default, "emu", "avd", "start").ConfigureAwait(false);
                        state = "Running";
                    }
                    // Otherwise the next fast start would open on a black screen.
                    if (asleep && Ready) await TryWakeAsync(default).ConfigureAwait(false);
                    if (Ready) await FlushAsync().ConfigureAwait(false);
                    // Normal close lets the emulator flush storage and save Quick Boot.
                    if (!running.RequestClose() && !running.Exit.IsCompleted)
                    {
                        await VerifyIdentityAsync(default).ConfigureAwait(false);
                        await CallAsync(15, default, "emu", "kill").ConfigureAwait(false);
                    }
                }
            }
            state = "Stopping";
            try { await running.Exit.WaitAsync(TimeSpan.FromSeconds(force ? 15 : 90)).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                throw new TimeoutException("The emulator is still closing. Check its window for prompts. Force stop can lose guest data.");
            }
            Release("Stopped");
            Write("Emulator stopped.");
        }
        finally { gate.Release(); }
    }
}
