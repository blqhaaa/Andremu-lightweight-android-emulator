using System.Diagnostics;
using System.Text;

namespace Andremu;

// Keep diagnostics on stderr out of binary captures and package-list parsing.
internal static class SdkCommand
{
    public static ProcessStartInfo Prepare(string root, string tool, params string[] arguments)
    {
        var folder = tool == "adb" ? "platform-tools" : "emulator";
        var directory = Path.GetFullPath(Path.Combine(root, folder));
        var info = new ProcessStartInfo(Path.Combine(directory, tool + ".exe"))
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        foreach (var name in new[] { "ANDROID_SERIAL", "ADB_SERVER_SOCKET", "ANDROID_ADB_SERVER_ADDRESS",
                      "ANDROID_ADB_SERVER_PORT", "ADB_SERVER_PORT", "ANDROID_I_WANT_MY_TCG" })
            info.Environment.Remove(name);
        info.Environment["ANDROID_HOME"] = info.Environment["ANDROID_SDK_ROOT"] = Path.GetFullPath(root);
        return info;
    }

    public static async Task<string> TextAsync(ProcessStartInfo info, int seconds, CancellationToken token,
                                               bool diagnostic = false)
    {
        var output = await RunAsync(info, seconds, token, 4 << 20, diagnostic).ConfigureAwait(false);
        return Encoding.UTF8.GetString(output).Trim();
    }

    public static async Task<byte[]> RunAsync(ProcessStartInfo info, int seconds, CancellationToken token,
                                               int limit, bool diagnostic = false)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(info.FileName))
            throw new FileNotFoundException($"Install the Android SDK component containing {Path.GetFileName(info.FileName)}.");
        using var proc = Process.Start(info) ?? throw new IOException("Unable to start Android SDK tool.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Windows anonymous pipes can still have a synchronous read pending after
        // cancellation. End our SDK client immediately to unblock both drains.
        // Do not kill an ADB server or any other descendant.
        using var onCancel = deadline.Token.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            var output = DrainAsync(proc.StandardOutput.BaseStream, limit, deadline.Token);
            var errors = DrainAsync(proc.StandardError.BaseStream, 64 << 10, deadline.Token);
            await Task.WhenAll(output, errors, proc.WaitForExitAsync(deadline.Token)).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            var bytes = output.Result;
            var error = Encoding.UTF8.GetString(errors.Result).Trim();
            if (diagnostic)
                return Encoding.UTF8.GetBytes($"{Encoding.UTF8.GetString(bytes)}\n{error}".Trim());
            if (proc.ExitCode != 0)
            {
                var details = $"{Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 2048))}\n{error}".Trim();
                throw new InvalidOperationException($"{Path.GetFileName(info.FileName)} exited with code {proc.ExitCode}. {details[..Math.Min(details.Length, 4096)]}");
            }
            return bytes;
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new TimeoutException($"{Path.GetFileName(info.FileName)} did not respond within {seconds} s.");
        }
    }

    private static async Task<byte[]> DrainAsync(Stream source, int maxBytes, CancellationToken token)
    {
        using var dest = new MemoryStream();
        var buffer = new byte[16384];
        var exceeded = false;
        int n;
        while ((n = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (dest.Length + n > maxBytes) exceeded = true;
            if (!exceeded) dest.Write(buffer, 0, n);
        }
        if (exceeded) throw new InvalidDataException("Android SDK command returned more data than allowed.");
        return dest.ToArray();
    }
}

