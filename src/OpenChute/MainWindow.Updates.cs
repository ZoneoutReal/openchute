using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using OpenChute.Core;

namespace OpenChute;

public partial class MainWindow
{
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromMinutes(2) };
    private readonly CancellationTokenSource updateLifetime = new();
    private bool checkingUpdate;
    private ReleaseUpdate? availableUpdate;
    private static Version InstalledVersion => typeof(App).Assembly.GetName().Version is { } version
        ? new Version(version.Major, version.Minor, version.Build) : new Version(0, 0, 0);

    private void StartUpdateChecks()
    {
        UpdateStatus.Text = $"Installed version {InstalledVersion}";
        updateTimer.Tick += async (_, _) =>
        {
            if (voiceSession || work is not null || requestingPermission || workingOnAccount)
                return;
            updateTimer.Interval = TimeSpan.FromHours(12);
            await CheckForUpdatesAsync();
        };
        updateTimer.Start();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs args) => await CheckForUpdatesAsync();

    private async Task CheckForUpdatesAsync()
    {
        if (checkingUpdate || updateLifetime.IsCancellationRequested)
            return;
        checkingUpdate = true;
        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.IsEnabled = false;
        UpdateStatus.Text = "Checking for updates…";
        availableUpdate = null;
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                { Timeout = TimeSpan.FromSeconds(20) };
            string architecture = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "win-x64",
                Architecture.Arm64 => "win-arm64",
                _ => ""
            };
            availableUpdate = await ReleaseUpdate.CheckAsync(client, InstalledVersion, architecture, updateLifetime.Token);
            UpdateStatus.Text = availableUpdate is { } update
                ? $"OpenChute {update.Version} is available. Install when you are ready."
                : $"Installed version {InstalledVersion} is current.";
            InstallUpdateButton.Visibility = availableUpdate is null ? Visibility.Collapsed : Visibility.Visible;
            UpdateMenu.Header = availableUpdate is { } found ? $"Update available ({found.Version})" : "Check for updates";
        }
        catch (OperationCanceledException) when (updateLifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            UpdateStatus.Text = "Could not check for updates. Try again later.";
            InstallUpdateButton.Visibility = Visibility.Collapsed;
            UpdateMenu.Header = "Check for updates";
        }
        finally
        {
            checkingUpdate = false;
            CheckUpdatesButton.IsEnabled = true;
            InstallUpdateButton.IsEnabled = availableUpdate is not null;
        }
    }

    private async void UpdateMenu_Click(object sender, RoutedEventArgs args)
    {
        ToggleSettings_Click(sender, args);
        UpdateStatus.BringIntoView();
        if (availableUpdate is null)
            await CheckForUpdatesAsync();
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs args)
    {
        if (availableUpdate is not { } update || checkingUpdate || voiceSession || work is not null)
            return;
        checkingUpdate = true;
        CheckUpdatesButton.IsEnabled = false;
        InstallUpdateButton.IsEnabled = false;
        UpdateStatus.Text = $"Downloading OpenChute {update.Version}…";
        string? installer = null;
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                { Timeout = TimeSpan.FromMinutes(8) };
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OpenChute", "updates");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
            deadline.CancelAfter(TimeSpan.FromMinutes(8));
            installer = await update.DownloadAsync(client, directory, deadline.Token);
            if (visiblePanel != Panel.Settings || voiceSession || work is not null ||
                updateLifetime.IsCancellationRequested || capturePausedForReply)
            {
                UpdateStatus.Text = "Download verified. Finish the current session and select Install again.";
                return;
            }

            // The installer has its own confirmation and checks that the app is closed
            // before modifying shortcuts. No files or session settings are removed here.
            Process.Start(new ProcessStartInfo(installer) { UseShellExecute = true });
            installer = null; // Windows setup owns the verified executable now.
            Close();
        }
        catch (OperationCanceledException) when (updateLifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            UpdateStatus.Text = "The update could not be downloaded or verified. Try again later.";
        }
        finally
        {
            if (installer is not null && File.Exists(installer))
                File.Delete(installer);
            checkingUpdate = false;
            CheckUpdatesButton.IsEnabled = true;
            InstallUpdateButton.IsEnabled = true;
        }
    }
}
