using System.Diagnostics;

namespace Andremu;

/// <summary>One local Android Emulator instance. Call StopAsync before Dispose.
/// Log may fire on a background thread. Process is borrowed for read-only telemetry.</summary>
public sealed partial class Session : IDisposable
{
    private readonly string root, home;
    private readonly Machine machine;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Queue<string> lines = new();
    private volatile CancellationTokenSource? activeOp;
    private volatile EmulatorProcess? runtime;
    private volatile InstanceLease? lease;
    private volatile string state = "Stopped";
    private volatile bool disposed;
    private bool identityVerified;

    public Session(string sdkRoot, string avdHome, Machine machine)
    {
        root = Path.GetFullPath(sdkRoot);
        home = Path.GetFullPath(avdHome);
        this.machine = machine;
        machine.Validate();
    }

    public event Action<string>? Log;
    public Process? Process => runtime?.Current;
    public string State => state;
    public bool Active => lease != null;
    public bool Ready => state == "Running" && runtime?.IsAlive == true;
    public bool Paused => state == "Paused";
    public string Graphics { get; private set; } = "";
    public string Serial => lease is { } held ? $"emulator-{held.Port}" : "";
    public TimeSpan? BootTime { get; private set; }
    public string InputNote { get; set; } = "";
    public string[] RecentLog { get { lock (lines) return lines.ToArray(); } }

    public static bool InUse(string avdHome, string id) => InstanceLease.InUse(avdHome, id);

    public static Task<string> AccelerationAsync(string sdkRoot) =>
        SdkCommand.TextAsync(SdkCommand.Prepare(sdkRoot, "emulator", "-accel-check"), 15, default, diagnostic: true);

    private void Write(string line)
    {
        line = line[..Math.Min(line.Length, 1200)];
        lock (lines)
        {
            if (lines.Count >= 200) lines.Dequeue();
            lines.Enqueue(line);
        }
        try { Log?.Invoke(line); }
        catch (InvalidOperationException) { /* UI already closed. */ }
    }

    public async Task StartAsync(string mode, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (Active) throw new InvalidOperationException("The instance is already active.");
            if (!File.Exists(Path.Combine(home, machine.Id + ".ini")) ||
                !File.Exists(Path.Combine(home, machine.Id + ".avd", "config.ini")))
                throw new FileNotFoundException("Missing AVD configuration. Repair this instance or create another.");
            if (!File.Exists(Path.Combine(root, "emulator", "emulator.exe")) ||
                !File.Exists(Path.Combine(root, "platform-tools", "adb.exe")))
                throw new FileNotFoundException("Install Android Emulator and SDK Platform Tools in the selected SDK.");
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
            activeOp = operation;
            lease = new InstanceLease(home, machine.Id);
            BootTime = null;
            var clock = Stopwatch.StartNew();
            try
            {
                while (true)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var info = EmulatorPolicy.Launch(root, home, machine, lease.Port, mode);
                    Graphics = mode == "safe" ? "software" : machine.Gpu;
                    identityVerified = false;
                    state = "Booting";
                    Write($"Starting {Serial} · {mode} boot · {Graphics} graphics");
                    if (machine.Ram < machine.ExpectedRam) Write($"The Android Emulator may raise RAM from {machine.Ram} to about {machine.ExpectedRam} MiB for this Android version.");
                    if (machine.SoftwareCpu) Write("Experimental CPU emulation enabled. Startup may take several minutes.");
                    int graphicsError = 0;
                    runtime = await Task.Run(() => new EmulatorProcess(info, line =>
                    {
                        if (EmulatorPolicy.GraphicsFailure(line)) Interlocked.Exchange(ref graphicsError, 1);
                        Write(line);
                    }), operation.Token).ConfigureAwait(false);
                    _ = ObserveExitAsync(runtime);
                    try
                    {
                        await WaitUntilReadyAsync(operation.Token).ConfigureAwait(false);
                        BootTime = clock.Elapsed;
                        await TryWakeAsync(operation.Token).ConfigureAwait(false);
                        Remember();
                        state = "Running";
                        Write($"Android reported sys.boot_completed=1 in {clock.Elapsed.TotalSeconds:F2} s.");
                        return;
                    }
                    catch (IOException) when (runtime.Exit.IsCompletedSuccessfully && runtime.Exit.Result != 0 &&
                                               graphicsError == 1 && Graphics != "software")
                    {
                        runtime.Dispose();
                        runtime = null;
                        Write("Graphics initialization failed. Retrying once with software graphics and snapshots disabled.");
                        mode = "safe";
                    }
                }
            }
            catch
            {
                if (runtime == null || runtime.Exit.IsCompleted) Release("Stopped");
                else
                {
                    state = "Boot incomplete";
                    Write("The emulator is still open. Check its window or stop the instance before restarting.");
                }
                throw;
            }
        }
        finally { activeOp = null; gate.Release(); }
    }

    private async Task WaitUntilReadyAsync(CancellationToken token)
    {
        var running = runtime!;
        var clock = Stopwatch.StartNew();
        var last = "No response from Android yet.";
        var timeout = TimeSpan.FromMinutes(machine.SoftwareCpu ? 12 : 4);
        while (clock.Elapsed < timeout)
        {
            token.ThrowIfCancellationRequested();
            if (running.Exit.IsCompleted)
            {
                var code = await running.Exit.ConfigureAwait(false);
                var reason = EmulatorPolicy.ExplainBootFailure(RecentLog, last);
                throw new IOException($"Emulator exited before Android was ready (code {code}). {reason}");
            }
            try
            {
                if (!identityVerified) await VerifyIdentityAsync(token).ConfigureAwait(false);
                var boot = await CallAsync(5, token, "shell", "getprop", "sys.boot_completed").ConfigureAwait(false);
                if (boot == "1" && !running.Exit.IsCompleted)
                {
                    var api = await CallAsync(5, token, "shell", "getprop", "ro.build.version.sdk").ConfigureAwait(false);
                    if (api != machine.Api.Split('.')[0])
                        throw new InvalidDataException($"Android reported API {api}, expected API {machine.Api}. Check your image and cold boot.");
                    Write($"Confirmed Android major API {api}. Selected SDK image {machine.Image}.");
                    return;
                }
                last = "Android has not finished starting.";
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
            {
                last = ex.Message;
            }
            var delay = clock.Elapsed.TotalSeconds switch { < 5 => 400, < 30 => 1000, _ => 2500 };
            await Task.WhenAny(running.Exit, Task.Delay(delay, token)).ConfigureAwait(false);
        }
        throw new TimeoutException($"Android readiness timed out. {last} Try a cold boot and check the SDK and virtualization diagnostics.");
    }

    private async Task ObserveExitAsync(EmulatorProcess observed)
    {
        int code;
        try { code = await observed.Exit.ConfigureAwait(false); }
        catch (Exception ex) { Write("Process monitoring failed. " + ex.Message); return; }
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (runtime != observed) return;
            Write($"Emulator exited with code {code}.");
            Release(code == 0 ? "Stopped" : "Crashed");
        }
        finally { gate.Release(); }
    }

    private void Release(string finalState, bool forget = true)
    {
        state = finalState;
        identityVerified = asleep = false;
        runtime?.Dispose();
        runtime = null;
        if (forget && lease != null)
        {
            try { File.Delete(RunningInstance.Location(home, machine.Id)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Write("Could not remove the stale reconnect record. " + ex.Message);
            }
        }
        lease?.Dispose();
        lease = null;
    }

    private void CancelOperation()
    {
        try { activeOp?.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        // Never silently kill a running guest. The process observer retains the
        // lease and releases OS resources once the user closes the emulator.
        disposed = true;
        CancelOperation();
        Log = null;
    }
}
