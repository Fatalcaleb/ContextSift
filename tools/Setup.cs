using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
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
            if (MessageBox.Show("Install ContextSift for this Windows user?", "ContextSift Setup",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
            {
                Install();
                Process.Start(Path.Combine(AppDirectory, "ContextSift.exe"));
            }
#endif
            return 0;
        }
        catch (Exception error)
        {
            if (args.Length != 0)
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
    private static void Install()
    {
        Directory.CreateDirectory(Root);
        var staging = Path.Combine(Root, "install-" + Guid.NewGuid().ToString("N"));
        var backup = staging + "-previous";
        try
        {
            Extract(staging);
            if (Directory.Exists(AppDirectory))
                Directory.Move(AppDirectory, backup);
            Directory.Move(staging, AppDirectory);
        }
        catch
        {
            if (Directory.Exists(backup) && !Directory.Exists(AppDirectory))
                Directory.Move(backup, AppDirectory);
            throw;
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
        }
        if (Directory.Exists(backup))
            Directory.Delete(backup, true);

        var executable = Path.Combine(AppDirectory, "ContextSift.exe");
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
            key.SetValue("DisplayVersion", "1.0.0");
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
