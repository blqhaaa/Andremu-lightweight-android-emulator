using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Andremu;

public static partial class Sdk
{
    // sdkmanager prompts without a trailing newline. Only answer an explicit request.
    static readonly Regex Prompt = new(@"(?:^|[\r\n])\s*Accept\?\s*\(y/n\):?\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static async Task InstallPackagesAsync(string root, string tools, string[] packages,
        IProgress<string> progress, CancellationToken token, Func<string, Task<bool>> acceptLicense)
    {
        var manager = Path.Combine(tools, "bin", "sdkmanager.bat");
        // ValidRoot restricts shell input. Package names come only from Missing(), after ImageDirectory validation.
        var args = string.Join(' ', packages.Select(p => "\"" + p + "\""));
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = $"/d /s /v:off /c \"\"{manager}\" \"--sdk_root={root}\" --channel=0 --install {args}\"",
            WorkingDirectory = Path.GetDirectoryName(manager)!,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["ANDROID_HOME"] = start.Environment["ANDROID_SDK_ROOT"] = root;
        foreach (string key in new[] { "REPO_OS_OVERRIDE", "SDK_TEST_BASE_URL", "SDKMANAGER_OPTS",
                                        "ANDROID_SDK_MANAGER_OPTS", "SDK_MANAGER_OPTS", "SDK_TEST_REPOSITORIES" })
            start.Environment.Remove(key);

        progress.Report("Installing " + string.Join(", ", packages) + "…");
        token.ThrowIfCancellationRequested();
        using var child = Process.Start(start) ?? throw new IOException("Unable to start Android SDK Manager.");
        var tail = new StringBuilder();
        var timer = Stopwatch.StartNew();
        using var stop = token.Register(() => StopInstaller(child));
        var warnings = LastWarningsAsync(child.StandardError, token);
        try
        {
            int n;
            var buffer = new char[2048];
            while ((n = await child.StandardOutput.ReadAsync(buffer, token)) > 0)
            {
                var chunk = new string(buffer, 0, n);
                tail.Append(chunk);
                if (tail.Length > 65536) tail.Remove(0, tail.Length - 65536);
                if (chunk.Contains(')') && Prompt.IsMatch(tail.ToString()))
                {
                    if (!await acceptLicense(tail.ToString().Trim()).WaitAsync(token))
                        throw new OperationCanceledException("SDK package license declined. Installation stopped.");
                    token.ThrowIfCancellationRequested();
                    await child.StandardInput.WriteLineAsync("y");
                    await child.StandardInput.FlushAsync(token);
                    tail.Clear();
                }
                else if (timer.ElapsedMilliseconds >= 250)
                {
                    timer.Restart();
                    var line = chunk.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries |
                                            StringSplitOptions.TrimEntries).LastOrDefault();
                    if (line != null) progress.Report(line[..Math.Min(line.Length, 200)]);
                }
            }
            await child.WaitForExitAsync(token);
            var warning = await warnings;
            var image = packages.FirstOrDefault(p => p.StartsWith("system-images;", StringComparison.Ordinal)) ?? DefaultImage;
            if (child.ExitCode != 0 || Missing(root, image).Intersect(packages).Any())
            {
                var detail = warning.Length > 0 ? warning : tail.ToString().Trim();
                throw new IOException($"Android SDK Manager could not finish (exit {child.ExitCode}). " +
                    "Check Java, free space and access to dl.google.com. " + detail[Math.Max(0, detail.Length - 1400)..]);
            }
        }
        catch
        {
            StopInstaller(child);
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    static void StopInstaller(Process child)
    {
        try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    static async Task<string> LastWarningsAsync(StreamReader reader, CancellationToken token)
    {
        string tail = "";
        var buffer = new char[2048];
        int n;
        while ((n = await reader.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            tail += new string(buffer, 0, n);
            if (tail.Length > 4096) tail = tail[^4096..];
        }
        return tail.Trim();
    }
}
