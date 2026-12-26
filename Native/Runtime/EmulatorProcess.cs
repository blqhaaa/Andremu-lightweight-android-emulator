using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Andremu;

// Android SDK builds may retain a tiny launcher parent. Only follow a QEMU
// process created by this exact launcher from its own SDK directory.
internal sealed class EmulatorProcess : IDisposable
{
    private readonly Process launcher;
    private readonly bool attached;
    private readonly string directory;
    private volatile Process? worker;
    public Process Current => worker ?? launcher;
    public Task<int> Exit { get; }
    public bool IsAlive
    {
        get
        {
            try { return !Exit.IsCompleted && !Current.HasExited; }
            catch (InvalidOperationException) { return false; }
        }
    }

    public EmulatorProcess(Process existing)
    {
        attached = true;
        launcher = existing;
        directory = "";
        // Keep a handle while the verified process is still alive. A PID alone
        // cannot supply exit information after Windows removes the process.
        _ = existing.SafeHandle;
        Exit = WatchExistingAsync();
    }

    private async Task<int> WatchExistingAsync()
    {
        await launcher.WaitForExitAsync().ConfigureAwait(false);
        return launcher.ExitCode;
    }

    public EmulatorProcess(ProcessStartInfo info, Action<string> write)
    {
        directory = Path.GetDirectoryName(info.FileName)! + Path.DirectorySeparatorChar;
        launcher = Process.Start(info) ?? throw new IOException("The emulator process could not start.");
        launcher.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) write(e.Data); };
        launcher.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) write(e.Data); };
        launcher.BeginOutputReadLine();
        launcher.BeginErrorReadLine();
        Exit = WatchAsync();
    }

    private async Task<int> WatchAsync()
    {
        // Find the worker at startup only. Waiting on process handles is event-driven.
        for (int n = 0; n < 8; n++)
        {
            if (!launcher.HasExited) await Task.Delay(n < 2 ? 200 : 1000).ConfigureAwait(false);
            worker = FindWorker();
            if (worker != null || launcher.HasExited) break;
        }
        // Start observing the SDK child immediately. It usually exits first.
        var childExit = worker?.WaitForExitAsync();
        await launcher.WaitForExitAsync().ConfigureAwait(false);
        worker ??= FindWorker();
        if (worker == null) return launcher.ExitCode;
        await (childExit ?? worker.WaitForExitAsync()).ConfigureAwait(false);
        return worker.ExitCode;
    }

    public bool RequestClose()
    {
        try
        {
            var target = Current;
            target.Refresh();
            return !target.HasExited && target.CloseMainWindow();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return false; }
    }

    public void Force()
    {
        // Do not kill the entire process tree. An SDK can spawn a shared ADB server.
        static void Kill(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) when (process.HasExited) { }
        }
        using var earlyWorker = !attached && worker == null ? FindWorker() : null;
        if ((worker ?? earlyWorker) is { } child) Kill(child);
        Kill(launcher);
    }

    private Process? FindWorker()
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry)) return null;
        do
        {
            if (entry.Parent != launcher.Id || !entry.Name.StartsWith("qemu-system-", StringComparison.OrdinalIgnoreCase)) continue;
            Process? candidate = null;
            try
            {
                candidate = Process.GetProcessById((int)entry.Pid);
                if (candidate.StartTime >= launcher.StartTime &&
                    candidate.MainModule?.FileName.StartsWith(directory, StringComparison.OrdinalIgnoreCase) == true)
                {
                    _ = candidate.SafeHandle;
                    return candidate;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException) { }
            candidate?.Dispose();
        } while (Process32NextW(snapshot, ref entry));
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Pid;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }

    [DllImport("kernel32.dll")]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll")]
    private static extern bool Process32FirstW(SafeFileHandle h, ref ProcessEntry p);
    [DllImport("kernel32.dll")]
    private static extern bool Process32NextW(SafeFileHandle h, ref ProcessEntry p);

    public void Dispose()
    {
        worker?.Dispose();
        launcher.Dispose();
    }
}
