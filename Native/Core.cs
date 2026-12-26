using System.Runtime.InteropServices;
using System.Text;

namespace Andremu;

// C# side of rust/src/lib.rs. The library ships next to Andremu.dll and is loaded from nowhere else.
internal static class Core
{
    internal enum Window { None, Front, Visible, Hidden }
    internal enum Rest { Stay, Sleep, Wake }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Sample
    {
        public long WorkingSet, PrivateBytes, PrivateWorkingSet, Cpu, ReadBytes, WriteBytes, Idle, Total, Free;
    }

    internal const uint Version = 1;

    static void Check(uint error)
    {
        // Gives callers the same IOException and UnauthorizedAccessException that .NET file calls throw.
        if (error != 0) throw Marshal.GetExceptionForHR(unchecked((int)(0x80070000 | error))) ?? new IOException($"Windows error {error}.");
    }

    internal static bool Compatible => andremu_version() == Version;

    internal static (long Total, long Free) Ram()
    {
        Check(andremu_ram(out var total, out var free));
        return (total, free);
    }

    internal static Sample Read(nint process)
    {
        var error = andremu_sample(process, out var sample);
        return error == 0 ? sample : throw new System.ComponentModel.Win32Exception((int)error);
    }

    internal static (long Logical, long? Physical) Usage(string folder)
    {
        folder = Path.GetFullPath(folder);
        Check(andremu_usage(folder, (nuint)folder.Length, out var logical, out var physical));
        return (logical, physical < 0 ? null : physical);
    }

    /// <summary>Deletes only the Quick Boot save. The device must be stopped and locked by the caller.</summary>
    internal static long ClearSave(string folder)
    {
        folder = Path.GetFullPath(folder);
        Check(andremu_clear_save(folder, (nuint)folder.Length, out var freed));
        return freed;
    }

    internal static string? Focus(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var name = new byte[256];
        var length = (int)andremu_focus(data, (nuint)data.Length, name, (nuint)name.Length);
        return length == 0 ? null : Encoding.ASCII.GetString(name, 0, length);
    }

    internal static (double? Fps, long Last) Frames(string text, long previous)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var fps = andremu_frames(data, (nuint)data.Length, previous, out var last);
        return (fps < 0 ? null : fps, last);
    }

    internal static Window Look(int pid) => (Window)andremu_window((uint)pid);

    internal static Rest Decide(int mode, Window window, bool asleep, long hidden, long away) =>
        (Rest)andremu_rest((uint)mode, (uint)window, asleep ? 1u : 0, (ulong)Math.Max(0, hidden), (ulong)Math.Max(0, away));

    const string Library = "andremu_core.dll";
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)] static extern uint andremu_version();
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)] static extern uint andremu_ram(out long total, out long free);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)] static extern uint andremu_sample(nint process, out Sample sample);
    [DllImport(Library, CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    static extern uint andremu_usage(string folder, nuint length, out long logical, out long physical);
    [DllImport(Library, CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    static extern uint andremu_clear_save(string folder, nuint length, out long freed);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    static extern nuint andremu_focus(byte[] text, nuint length, byte[] name, nuint capacity);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    static extern double andremu_frames(byte[] text, nuint length, long previous, out long last);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)] static extern uint andremu_window(uint pid);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    static extern uint andremu_rest(uint mode, uint window, uint asleep, ulong hidden, ulong away);
}
