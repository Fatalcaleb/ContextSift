using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Setup
{
    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ContextSift";
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ContextSift");
    private static readonly string AppDirectory = Path.Combine(Root, "App");
    private static readonly string Shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "ContextSift.lnk");

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
#if UNINSTALLER
            if (MessageBox.Show("Remove the ContextSift app? Saved web pages will stay on this device.",
                "ContextSift", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                Uninstall();
#else
            if (args.Length == 2 && args[0] == "--extract")
            {
                Extract(Path.GetFullPath(args[1]));
                return 0;
            }
            if (args.Length == 3 && args[0] == "--update-from")
            {
                ApplyUpdate(args[1], args[2]);
                return 0;
            }
            if (MessageBox.Show("Install ContextSift for this Windows user?", "ContextSift Setup",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
            {
                Install(false);
                LaunchApp();
            }
#endif
            return 0;
        }
        catch (Exception error)
        {
            if (args.Length == 2 && args[0] == "--extract")
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "ContextSift-Setup-error.txt"), error.ToString());
            else
                MessageBox.Show(error.Message, "ContextSift Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

#if UNINSTALLER
    private static void Uninstall()
    {
        if (Directory.Exists(AppDirectory))
            Directory.Delete(AppDirectory, true);
        File.Delete(Shortcut);
        Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, false);
        var self = Process.GetCurrentProcess().MainModule.FileName;
        var launch = new ProcessStartInfo("cmd.exe");
        launch.Arguments = "/d /v:off /c ping 127.0.0.1 -n 3 >nul & del /q \"" + self + "\"";
        launch.CreateNoWindow = true;
        launch.UseShellExecute = false;
        Process.Start(launch);
    }
#else
    private static Version SetupVersion { get { return Assembly.GetExecutingAssembly().GetName().Version; } }
    private static string AppExecutable { get { return Path.Combine(AppDirectory, "ContextSift.exe"); } }

    private static void ApplyUpdate(string processId, string started)
    {
        int id;
        long startTicks;
        if (!int.TryParse(processId, out id) || !long.TryParse(started, out startTicks) || id <= 0 || startTicks <= 0)
            throw new ArgumentException("The update did not identify its ContextSift process.");

        Process caller = null;
        try { caller = Process.GetProcessById(id); }
        catch (ArgumentException) { }
        using (caller)
        {
            if (caller != null)
            {
                try
                {
                    if (!caller.HasExited && (caller.StartTime.ToUniversalTime().Ticks != startTicks ||
                        !string.Equals(caller.MainModule.FileName, AppExecutable, StringComparison.OrdinalIgnoreCase)))
                        throw new IOException("The update could not confirm that ContextSift started the installer.");
                }
                catch (InvalidOperationException)
                {
                    // The app can exit between HasExited and reading its process information.
                    if (!caller.HasExited) throw;
                }
                if (!caller.WaitForExit(30000))
                    throw new IOException("Close ContextSift before installing the update.");
            }
        }

        try { Install(true); }
        catch
        {
            if (File.Exists(AppExecutable)) LaunchApp();
            throw;
        }
        LaunchApp();
    }

    private static void LaunchApp()
    {
        Process.Start(new ProcessStartInfo(AppExecutable) { WorkingDirectory = AppDirectory, UseShellExecute = true });
    }

    private static void Install(bool update)
    {
        Directory.CreateDirectory(Root);
        using (var gate = new Mutex(false, @"Local\ContextSift-Install"))
        {
            try
            {
                if (!gate.WaitOne(0))
                    throw new IOException("Another ContextSift installation is running.");
            }
            catch (AbandonedMutexException) { }
            try { InstallFiles(update); }
            finally { gate.ReleaseMutex(); }
        }
    }

    private static void InstallFiles(bool update)
    {
        if (update && !File.Exists(AppExecutable))
            throw new IOException("The installed copy of ContextSift could not be found.");
        if (File.Exists(AppExecutable))
        {
            var current = FileVersionInfo.GetVersionInfo(AppExecutable);
            var installed = new Version(current.FileMajorPart, current.FileMinorPart, current.FileBuildPart, current.FilePrivatePart);
            if (installed > SetupVersion || update && installed == SetupVersion)
                throw new IOException("This installer is not newer than the installed version of ContextSift.");
        }
        foreach (var process in Process.GetProcessesByName("ContextSift"))
        using (process)
        {
            string executable;
            try { executable = process.MainModule.FileName; }
            catch (InvalidOperationException) { continue; }
            catch (Win32Exception) { continue; }
            if (string.Equals(executable, AppExecutable, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Close all ContextSift windows before installing.");
        }

        var staging = Path.Combine(Root, "install-" + Guid.NewGuid().ToString("N"));
        var backup = staging + "-previous";
        var activated = false;
        try
        {
            Extract(staging);
            if (!File.Exists(Path.Combine(staging, "ContextSift.exe")))
                throw new IOException("The installer is missing the ContextSift program.");
            if (Directory.Exists(AppDirectory))
                Directory.Move(AppDirectory, backup);
            Directory.Move(staging, AppDirectory);
            activated = true;
            RegisterInstall();
        }
        catch
        {
            if (activated)
                Directory.Move(AppDirectory, staging);
            if (Directory.Exists(backup) && !Directory.Exists(AppDirectory))
                Directory.Move(backup, AppDirectory);
            throw;
        }
        finally
        {
            if (Directory.Exists(staging))
                DeleteStaging(staging);
        }
        if (Directory.Exists(backup))
            DeleteStaging(backup);
    }

    private static void DeleteStaging(string directory)
    {
        try { Directory.Delete(directory, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void RegisterInstall()
    {
        var executable = AppExecutable;
        var uninstall = Path.Combine(Root, "Uninstall.exe");
        File.Copy(Path.Combine(AppDirectory, "Uninstall.exe"), uninstall, true);
        Directory.CreateDirectory(Path.GetDirectoryName(Shortcut));
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(Shortcut);
        link.TargetPath = executable;
        link.WorkingDirectory = AppDirectory;
        link.Description = "ContextSift";
        link.Save();

        using (var key = Registry.CurrentUser.CreateSubKey(RegistryPath))
        {
            key.SetValue("DisplayName", "ContextSift");
            key.SetValue("DisplayVersion", SetupVersion.ToString(3));
            key.SetValue("DisplayIcon", executable);
            key.SetValue("InstallLocation", AppDirectory);
            key.SetValue("UninstallString", "\"" + uninstall + "\"");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }
    }

    private static void Extract(string target)
    {
        if (Directory.Exists(target) && Directory.GetFileSystemEntries(target).Length > 0)
            throw new IOException("Choose an empty extraction directory.");
        Directory.CreateDirectory(target);
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ContextSift.Payload"))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            archive.ExtractToDirectory(target);
    }
#endif
}
