using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace Andremu;

internal static class Host
{
    [DllImport("kernel32")] static extern bool IsProcessorFeaturePresent(int feature);
    [DllImport("WinHvPlatform.dll")] static extern int WHvGetCapability(int code, out int value, uint size, out uint written);
    public static bool? Hypervisor
    {
        get
        {
            try { return WHvGetCapability(0, out var value, 4, out _) == 0 ? value != 0 : null; }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
        }
    }
    public static bool Firmware => IsProcessorFeaturePresent(21);
    public static string Graphics()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (key != null)
            {
                List<string> cards = [];
                foreach (var name in key.GetSubKeyNames().Where(s => s.Length == 4 && s.All(char.IsDigit)))
                {
                    using var sub = key.OpenSubKey(name);
                    if (sub?.GetValue("DriverDesc") is string gpu) cards.Add(gpu + "  " + sub.GetValue("DriverVersion"));
                }
                if (cards.Count > 0) return string.Join(" / ", cards);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        return "Adapter unavailable";
    }
    public static (long Total, long Free) Ram()
    {
        var (total, free) = Core.Ram();
        return (total >> 20, free >> 20);
    }
    public static (long Logical, long? Physical) Usage(string dir) => Core.Usage(dir);
    public static Reading Read(Process p)
    {
        static long? Known(long value) => value < 0 ? null : value;
        var s = Core.Read(p.Handle);
        return new(DateTime.UtcNow, Stopwatch.GetTimestamp(), p.Id, s.WorkingSet, s.PrivateBytes, Known(s.PrivateWorkingSet),
            s.Cpu / (double)TimeSpan.TicksPerMillisecond, Known(s.ReadBytes), Known(s.WriteBytes), Known(s.Idle), Known(s.Total), s.Free >> 20);
    }
}

internal record Reading(DateTime Utc, long Stamp, int Pid, long WorkingSet, long PrivateBytes, long? PrivateWorkingSet, double CpuMs,
    long? ReadBytes, long? WriteBytes, long? Idle, long? Total, long FreeMiB)
{
    public double Cpu(Reading prev) => 100 * (CpuMs - prev.CpuMs) /
        (Environment.ProcessorCount * Stopwatch.GetElapsedTime(prev.Stamp, Stamp).TotalMilliseconds);
    public double? HostCpu(Reading prev) => Total - prev.Total > 0 ? 100.0 - 100.0 * (Idle - prev.Idle) / (Total - prev.Total) : null;
}

internal sealed class Governor
{
    bool limited;
    int clear;
    DateTime changed;
    public bool Economy { get; private set; }
    public bool Pressure { get; private set; }
    internal bool Evaluate(long free, bool eco, bool onBattery, DateTime now)
    {
        if (free < 450) { limited = true; clear = 0; }
        else if (free > 800 && ++clear >= 3) limited = false;
        else if (free <= 800) clear = 0;
        var target = limited || eco || onBattery;
        Pressure = limited;
        if (Economy != target && (limited || now - changed >= TimeSpan.FromSeconds(15)))
        {
            changed = now;
            Economy = target;
        }
        return Economy;
    }
    public void Apply(Process vm, Preferences p)
    {
        var low = Evaluate(Host.Ram().Free, p.Eco, p.BatterySaver && SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline, DateTime.UtcNow);
        var priority = vm.PriorityClass;
        if (low && priority == ProcessPriorityClass.Normal) vm.PriorityClass = ProcessPriorityClass.BelowNormal;
        if (!low && priority == ProcessPriorityClass.BelowNormal) vm.PriorityClass = ProcessPriorityClass.Normal;
    }
}

internal static class Benchmark
{
    internal static async Task<string> Record(string root, Process target, int seconds, string scenario, CancellationToken token,
        double? startupMs = null, double? bootMs = null, Machine? machine = null)
    {
        Directory.CreateDirectory(root);
        var list = new List<Reading> { Host.Read(target) };
        for (var i = 0; i < seconds; i++)
        {
            await Task.Delay(1000, token);
            list.Add(Host.Read(target));
        }
        var a = list[0];
        var b = list[^1];
        var summary = new
        {
            version = Application.ProductVersion,
            scenario,
            startupMs,
            bootMs,
            seconds = Stopwatch.GetElapsedTime(a.Stamp, b.Stamp).TotalSeconds,
            logicalProcessors = Environment.ProcessorCount,
            guestRequestedMiB = machine?.Ram,
            profile = machine?.Profile,
            image = machine?.Image,
            cpuPercent = b.Cpu(a),
            hostCpuPercent = b.HostCpu(a),
            avgWorkingSetMiB = list.Average(r => r.WorkingSet) / 1048576,
            avgPrivateWorkingSetMiB = list.Average(r => r.PrivateWorkingSet) / 1048576,
            avgShareableWorkingSetMiB = list.Average(r => r.WorkingSet - r.PrivateWorkingSet) / 1048576,
            peakWorkingSetMiB = list.Max(r => r.WorkingSet) / 1048576.0,
            avgPrivateCommitMiB = list.Average(r => r.PrivateBytes) / 1048576,
            readBytes = b.ReadBytes - a.ReadBytes,
            writeBytes = b.WriteBytes - a.WriteBytes,
            samples = list
        };
        var file = Path.Combine(root, $"sample-{a.Utc:yyyyMMdd-HHmmss-fff}.json");
        Store.Write(file, JsonSerializer.Serialize(summary, Store.Json));
        return file;
    }
}
