using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Text.Json;

namespace ContextSift.Windows;

public partial class UpdateWindow : Window
{
    internal static Version InstalledVersion { get; } =
        Version.Parse(typeof(UpdateWindow).Assembly.GetName().Version!.ToString(3));
    internal static string InstallationRoot { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ContextSift");
    private static bool IsInstalled =>
        string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            Path.Combine(InstallationRoot, "App"), StringComparison.OrdinalIgnoreCase);

    private readonly CancellationTokenSource lifetime = new();
    private readonly GitHubUpdater updater = new();
    private WindowsUpdate? available;
    private string? savedToken;
    private bool working;
    private bool checking;

    public UpdateWindow()
    {
        InitializeComponent();
        InstalledText.Text = $"Installed version {InstalledVersion}";
        try
        {
            savedToken = UpdateCredentials.Read();
            Remember.IsChecked = savedToken is not null;
            ForgetButton.Visibility = savedToken is null ? Visibility.Collapsed : Visibility.Visible;
            UpdateStatus.Text = savedToken is null
                ? "Updates use GitHub. Local documents and saved pages still work offline."
                : "A GitHub token is saved in Windows Credential Manager.";
        }
        catch (Win32Exception)
        {
            UpdateStatus.Text = "Windows Credential Manager is unavailable. You can use a token for this check only.";
        }
    }

    private string Token => TokenBox.Password.Trim() is { Length: > 0 } entered ? entered : savedToken ?? "";

    private void TokenChanged(object sender, RoutedEventArgs args)
    {
        available = null;
        InstallButton.Visibility = Visibility.Collapsed;
    }

    private async void CheckClick(object sender, RoutedEventArgs args)
    {
        var token = Token;
        if (token.Length > 0 && (!token.StartsWith("github_pat_", StringComparison.Ordinal) || !token.All(character =>
            char.IsAsciiLetterOrDigit(character) || character == '_')))
        {
            UpdateStatus.Text = "Enter a fine-grained GitHub token to check this private repository.";
            TokenBox.Focus();
            return;
        }

        available = null;
        InstallButton.Visibility = Visibility.Collapsed;
        checking = true;
        await RunAsync("Checking GitHub…", async () =>
        {
            available = await updater.CheckAsync(InstalledVersion, token, lifetime.Token);
            var remembered = "";
            if (Remember.IsChecked == true && token.Length > 0)
            {
                try
                {
                    UpdateCredentials.Save(token);
                    savedToken = token;
                    ForgetButton.Visibility = Visibility.Visible;
                }
                catch (Win32Exception)
                {
                    remembered = " The token could not be saved.";
                }
            }
            else if (savedToken is not null)
            {
                try
                {
                    UpdateCredentials.Remove();
                    savedToken = null;
                    ForgetButton.Visibility = Visibility.Collapsed;
                }
                catch (Win32Exception)
                {
                    remembered = " The saved token could not be removed.";
                }
            }
            UpdateStatus.Text = (available is null ? "ContextSift is up to date." :
                $"ContextSift {available.Version} is available ({available.Size / (1024d * 1024):N0} MB).") + remembered;
            InstallButton.Visibility = available is null ? Visibility.Collapsed : Visibility.Visible;
        });
        checking = false;
    }

    private async void InstallClick(object sender, RoutedEventArgs args)
    {
        if (available is not { } update || working)
            return;
        var prompt = IsInstalled ? "ContextSift will close to install the update and reopen afterward."
            : "ContextSift will close and the installer will open.";
        if (MessageBox.Show(this, $"{prompt} Copy any brief or pasted text you want to keep before continuing.",
                "Install ContextSift update", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        var token = Token;
        await RunAsync("Downloading and verifying the installer…", async () =>
        {
            var root = Path.Combine(InstallationRoot, "Updates");
            RemoveOldDownloads(root);
            DownloadProgress.Value = 0;
            DownloadProgress.Visibility = Visibility.Visible;
            var file = await updater.DownloadAsync(update, token, root, new Progress<double>(value => DownloadProgress.Value = value),
                lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            var launch = new ProcessStartInfo(file) { UseShellExecute = false };
            if (IsInstalled)
            {
                using var current = Process.GetCurrentProcess();
                launch.ArgumentList.Add("--update-from");
                launch.ArgumentList.Add(current.Id.ToString(CultureInfo.InvariantCulture));
                launch.ArgumentList.Add(current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
            }
            using var installer = Process.Start(launch) ?? throw new IOException("The verified installer could not be started.");
            Application.Current.Shutdown();
        });
    }

    private async Task RunAsync(string message, Func<Task> action)
    {
        if (working)
            return;
        working = true;
        CheckButton.IsEnabled = InstallButton.IsEnabled = TokenBox.IsEnabled = Remember.IsEnabled = ForgetButton.IsEnabled = false;
        UpdateStatus.Text = message;
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
        {
            UpdateStatus.Text = checking ? "GitHub did not answer in time." : "The update download timed out.";
        }
        catch (OperationCanceledException)
        {
            // Closing the dialog cancels the request.
        }
        catch (InvalidDataException error)
        {
            UpdateStatus.Text = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or HttpRequestException or JsonException)
        {
            UpdateStatus.Text = checking ? "Could not check GitHub. Verify the connection and try again."
                : "Could not download or start the installer. Check your connection and try again.";
        }
        finally
        {
            working = false;
            DownloadProgress.Visibility = Visibility.Collapsed;
            CheckButton.IsEnabled = InstallButton.IsEnabled = TokenBox.IsEnabled = Remember.IsEnabled = ForgetButton.IsEnabled = true;
            if (lifetime.IsCancellationRequested)
                DisposeRequests();
        }
    }

    private void ForgetClick(object sender, RoutedEventArgs args)
    {
        try
        {
            UpdateCredentials.Remove();
            savedToken = null;
            Remember.IsChecked = false;
            ForgetButton.Visibility = Visibility.Collapsed;
            available = null;
            InstallButton.Visibility = Visibility.Collapsed;
            UpdateStatus.Text = "The saved GitHub token was removed.";
        }
        catch (Win32Exception)
        {
            UpdateStatus.Text = "Windows could not remove the saved update token.";
        }
    }

    private void CloseClick(object sender, RoutedEventArgs args) => Close();

    protected override void OnClosed(EventArgs e)
    {
        lifetime.Cancel();
        if (!working)
            DisposeRequests();
        base.OnClosed(e);
    }

    private void DisposeRequests()
    {
        updater.Dispose();
        lifetime.Dispose();
    }

    private void OpenTokenSettings(object sender, RoutedEventArgs args)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/settings/personal-access-tokens/new") { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            // The token can also be created directly from GitHub settings.
        }
    }

    private static void RemoveOldDownloads(string root)
    {
        if (!Directory.Exists(root))
            return;
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out _) ||
                Directory.GetCreationTimeUtc(folder) > DateTime.UtcNow.AddDays(-1) ||
                File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                continue;
            try
            {
                File.Delete(Path.Combine(folder, GitHubUpdater.InstallerName));
                File.Delete(Path.Combine(folder, GitHubUpdater.InstallerName + ".part"));
                Directory.Delete(folder);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // An in-use download can be cleaned up at a later update.
            }
        }
    }
}
