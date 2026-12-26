using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Andremu.Setup;

internal static class Program
{
    const string Registration = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Andremu";
    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    static string Link => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "ANDREMU.lnk");

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--verify"]) return Verify();
        ApplicationConfiguration.Initialize();
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathFullyQualified(local) || !Path.IsPathFullyQualified(Link))
                throw new DirectoryNotFoundException("Cannot locate your Windows profile.");
            string root = Path.Combine(local, "Programs", "Andremu");
            var dist = new Distribution(root);
            bool remove = Paths.Equals(Environment.ProcessPath, dist.Uninstaller);
            if (args.Length != 0 && !(remove && args is ["--uninstall"]))
                throw new ArgumentException("Run the installer directly or use Windows Installed apps to uninstall.");

            using var guard = new Mutex(true, @"Local\Andremu.Setup", out bool first);
            if (!first) throw new InvalidOperationException("Another setup is already open.");
            if (!Confirm(remove, root)) return 0;
            foreach (var proc in Process.GetProcessesByName("Andremu"))
            {
                using (proc)
                {
                    if (proc.HasExited) continue;
                    if (Paths.Equals(proc.MainModule?.FileName, dist.Executable))
                        throw new InvalidOperationException("Close ANDREMU before continuing.");
                }
            }
            using (var key = Registry.CurrentUser.OpenSubKey(Registration))
                if (key != null && !Paths.Equals(key.GetValue("InstallLocation") as string, root))
                    throw new IOException("An unrelated ANDREMU registration already exists.");
            if (remove)
            {
                dist.Remove(() =>
                {
                    if (File.Exists(Link) && Shortcut(Link, null) is string target && Paths.Equals(target, dist.Executable))
                        File.Delete(Link);
                    Registry.CurrentUser.DeleteSubKey(Registration, false);
                });
                MessageBox.Show("ANDREMU has been removed. Your settings, Android SDK and instances were kept.", "ANDREMU");
            }
            else
            {
                if (File.Exists(Link) && !Paths.Equals(Shortcut(Link, null), dist.Executable))
                    throw new IOException($"Move the existing shortcut at {Link} before installing.");
                dist.Install(() => Register(dist, root));
                if (MessageBox.Show("ANDREMU is ready in the Start menu. Open it now?", "Installation complete",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start(new ProcessStartInfo(dist.Executable) { WorkingDirectory = root, UseShellExecute = false });
            }
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "ANDREMU setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static bool Confirm(bool remove, string root)
    {
        var proceed = new TaskDialogButton(remove ? "Uninstall" : "Install");
        return TaskDialog.ShowDialog(new TaskDialogPage
        {
            Caption = "ANDREMU setup",
            Heading = remove ? "Remove ANDREMU?" : $"Install ANDREMU {Distribution.Version.ToString(3)} for this user?",
            Text = root + Environment.NewLine + Environment.NewLine + (remove
                ? "This removes the installed application and Start menu shortcut. Your Android SDK, settings and virtual devices will remain on this PC."
                : "This adds a Start menu shortcut and a Windows uninstall entry. Existing instances and settings stay in place. Android tools and images are installed separately."),
            Buttons = { proceed, TaskDialogButton.Cancel },
            DefaultButton = remove ? TaskDialogButton.Cancel : proceed,
            AllowCancel = true
        }) == proceed;
    }

    static string Shortcut(string path, string? target)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic item = shell.CreateShortcut(path);
            try
            {
                if (target != null)
                {
                    item.TargetPath = target;
                    item.WorkingDirectory = Path.GetDirectoryName(target);
                    item.Description = "ANDREMU Android workspace";
                    item.Save();
                }
                return (string)item.TargetPath;
            }
            finally { Marshal.FinalReleaseComObject(item); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    static void Register(Distribution dist, string root)
    {
        bool newLink = !File.Exists(Link);
        Dictionary<string, object>? prior = null;
        using (var old = Registry.CurrentUser.OpenSubKey(Registration))
            if (old != null) prior = old.GetValueNames().ToDictionary(name => name, name => old.GetValue(name)!);
        try
        {
            if (newLink)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Link)!);
                Shortcut(Link, dist.Executable);
            }
            using var key = Registry.CurrentUser.CreateSubKey(Registration);
            key.SetValue("DisplayName", "ANDREMU");
            key.SetValue("InstallLocation", root);
            key.SetValue("DisplayVersion", Distribution.Version.ToString(3));
            key.SetValue("DisplayIcon", dist.Executable);
            key.SetValue("UninstallString", $"\"{dist.Uninstaller}\" --uninstall");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }
        catch
        {
            if (newLink) File.Delete(Link);
            if (prior == null) Registry.CurrentUser.DeleteSubKey(Registration, false);
            else
            {
                using var key = Registry.CurrentUser.CreateSubKey(Registration);
                foreach (var (name, value) in prior) key.SetValue(name, value);
            }
            throw;
        }
    }

    static int Verify()
    {
        // Isolated smoke test, deliberately no shell integration or registry changes.
        var scratch = Directory.CreateTempSubdirectory("Andremu-setup-check-");
        try
        {
            string folder = Path.Combine(scratch.FullName, "test installation");
            string extra = Path.Combine(folder, "user.txt");
            var dist = new Distribution(folder);
            int calls = 0;
            dist.Install(() => calls++);
            if (!File.Exists(dist.Executable) || !File.Exists(dist.Uninstaller)) return 2;
            File.WriteAllText(extra, "retain");
            try { dist.Install(() => throw new ApplicationException("Registration failed")); return 3; }
            catch (ApplicationException) { }
            if (!File.Exists(dist.Executable)) return 4;
            dist.Install(() => calls++);
            File.AppendAllText(dist.Executable, "changed");
            try { dist.Remove(() => calls++); return 5; }
            catch (IOException) { }
            File.Delete(dist.Executable);
            dist.Install(() => calls++);
            try { dist.Remove(() => throw new ApplicationException("Removal failed")); return 7; }
            catch (ApplicationException) { }
            if (!File.Exists(dist.Executable) || !File.Exists(dist.Uninstaller)) return 8;
            dist.Remove(() => calls++);
            if (calls != 4 || Directory.GetFiles(folder).Length != 1 || File.ReadAllText(extra) != "retain") return 6;
            File.Delete(extra);
            Directory.Delete(folder);
            scratch.Delete();
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(scratch.FullName, "failure.txt"), ex.ToString());
            return 1;
        }
    }
}
