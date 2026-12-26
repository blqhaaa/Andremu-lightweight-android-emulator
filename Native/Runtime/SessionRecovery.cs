using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Andremu;

// A record is only a hint. It never contains executable paths, shell commands
// or credentials, and cannot alone authorize control of an existing process.
internal sealed record RunningInstance(int Pid, long CreatedUtc, int Port, string Gpu)
{
    internal static string Location(string home, string id) =>
        Path.Combine(home, EmulatorPolicy.ValidId(id) + ".running");

    internal static RunningInstance? Read(string home, string id)
    {
        var path = Location(home, id);
        if (!File.Exists(path) || new FileInfo(path).Length > 1024) return null;
        try
        {
            var entry = JsonSerializer.Deserialize<RunningInstance>(File.ReadAllText(path));
            return entry is { Pid: > 0, Port: >= 5554 and <= 5584, Gpu: "host" or "software" or "auto" }
                && entry.Port % 2 == 0 ? entry : null;
        }
        catch (JsonException) { return null; }
    }

    internal Process? FindAlive()
    {
        Process? p = null;
        try
        {
            p = Process.GetProcessById(Pid);
            if (!p.HasExited && p.StartTime.ToUniversalTime().Ticks == CreatedUtc) return p;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        p?.Dispose();
        return null;
    }

    internal void Write(string home, string id) => Store.Write(Location(home, id), JsonSerializer.Serialize(this));

    internal bool OwnsConsole() => OwnsLoopback(2) || OwnsLoopback(23);

    // MIB_TCPROW_OWNER_PID and MIB_TCP6ROW_OWNER_PID. Ports are network-endian.
    private bool OwnsLoopback(int family)
    {
        int length = 0;
        var error = GetExtendedTcpTable(null, ref length, false, family, 3, 0);
        for (int attempt = 0; attempt < 3 && error == 122 && length is > 0 and <= 16777216; attempt++)
        {
            var table = new byte[length];
            error = GetExtendedTcpTable(table, ref length, false, family, 3, 0);
            if (error != 0) continue;
            int size = family == 2 ? 24 : 56;
            int count = Math.Min(BitConverter.ToInt32(table), (table.Length - 4) / size);
            for (int i = 0; i < count; i++)
            {
                var row = table.AsSpan(4 + size * i, size);
                if (BinaryPrimitives.ReadInt32LittleEndian(row[^4..]) != Pid ||
                    BinaryPrimitives.ReadUInt16BigEndian(row[(family == 2 ? 8 : 20)..]) != Port) continue;
                if (IPAddress.IsLoopback(new IPAddress(family == 2 ? row[4..8] : row[..16]))) return true;
            }
        }
        return false;
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetExtendedTcpTable([Out] byte[]? table, ref int length, bool sort,
                                                  int family, int tableClass, int reserved);
}

public sealed partial class Session
{
    private void Remember()
    {
        try
        {
            var p = runtime!.Current;
            new RunningInstance(p.Id, p.StartTime.ToUniversalTime().Ticks, lease!.Port, Graphics).Write(home, machine.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            Write("Unable to save the reconnect record. Keep the manager open. " + ex.Message);
        }
    }

    public async Task<bool> TryReconnectAsync(CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (Active) throw new InvalidOperationException("The instance is already active.");
            var record = RunningInstance.Read(home, machine.Id);
            var p = record?.FindAlive();
            if (p == null || record == null) return false;
            try
            {
                var executable = p.MainModule?.FileName;
                var directory = Path.Combine(root, "emulator") + Path.DirectorySeparatorChar;
                if (executable == null || !executable.StartsWith(directory, StringComparison.OrdinalIgnoreCase) ||
                    !(p.ProcessName.Equals("emulator", StringComparison.OrdinalIgnoreCase) ||
                      p.ProcessName.StartsWith("qemu-system-", StringComparison.OrdinalIgnoreCase)) ||
                    !record.OwnsConsole())
                    throw new IOException("Cannot verify the previous instance. Close its emulator window first.");

                lease = new InstanceLease(home, machine.Id, record.Port);
                runtime = new EmulatorProcess(p);
                state = "Reconnecting";
                await VerifyIdentityAsync(token).ConfigureAwait(false);
                var status = await CallAsync(5, token, "emu", "avd", "status").ConfigureAwait(false);
                bool paused = status.Contains("stopped", StringComparison.OrdinalIgnoreCase);
                if (!paused && await CallAsync(5, token, "shell", "getprop", "sys.boot_completed").ConfigureAwait(false) != "1")
                    throw new IOException("The previous Android instance is still starting. Retry in a moment.");
                if (!paused) await TryWakeAsync(token).ConfigureAwait(false);
                else asleep = true; // Unknown until it resumes. The wake script changes nothing when the screen is on.
                state = paused ? "Paused" : "Running";
                Graphics = record.Gpu;
                BootTime = null;
                _ = ObserveExitAsync(runtime);
                Write($"Reconnected to {Serial}.");
                return true;
            }
            catch
            {
                Release("Stopped", forget: false);
                p.Dispose();
                throw;
            }
        }
        finally { gate.Release(); }
    }
}
