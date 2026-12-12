using System.Windows;

namespace ContextSift.Windows;

internal static class Program
{
    internal static bool UsesStoreUpdates { get; } =
#if CONTEXTSIFT_STORE
        true;
#else
        false;
#endif

    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application();
        var window = new MainWindow();
        if (args is ["--verify", var folder])
        {
            if (UsesStoreUpdates && Environment.GetEnvironmentVariable("CONTEXTSIFT_CAPTURE_UI") == "1")
            {
                window.Width = 1440;
                window.Height = 850;
            }
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.Loaded += async (_, _) =>
            {
                int code;
                try
                {
                    await WindowsVerification.RunAsync(window, folder);
                    code = 0;
                }
                catch (Exception error)
                {
                    System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "windows-ui-result.txt"), error.ToString());
                    code = 1;
                }
                app.Shutdown(code);
            };
        }
        else
        {
            if (!UsesStoreUpdates)
                window.Loaded += async (_, _) => await window.CheckForUpdateOnStartupAsync();
            if (args is [var path] && System.IO.File.Exists(path))
                window.Loaded += async (_, _) => await window.ImportFileAsync(path);
        }
        return app.Run(window);
    }
}
