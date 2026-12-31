using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MusicSorter.Core;
using Velopack;
using Velopack.Sources;

namespace MusicSorter.Desktop;

internal sealed class UpdatesWindow : Window
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 1_048_576 };
    private static readonly ReleaseUpdates Releases = new(Http);
    private static readonly Assembly Assembly = typeof(UpdatesWindow).Assembly;
    private static readonly Version Installed = Assembly.GetName().Version ?? new Version(0, 0, 0);
    private static readonly string? Channel = Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(x => x.Key == "MusicSorterReleaseChannel")?.Value;
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 44 };
    private readonly Button _check = new() { Content = "Check again" };
    private readonly Button _install = new() { Content = "Install and restart", IsVisible = false };
    private readonly Button _download = new() { Content = "Open GitHub releases" };
    private readonly ProgressBar _progress = new() { Maximum = 100, IsVisible = false };
    private readonly CancellationTokenSource _closed = new();
    private UpdateManager? _manager;
    private UpdateInfo? _update;
    private Uri _target = ReleaseUpdates.ReleasesPage;
    private bool _busy;

    private static string? Archive =>
        OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64 ? ReleaseUpdates.WindowsArchive :
        OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64 ? ReleaseUpdates.LinuxX64Archive :
        OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? ReleaseUpdates.LinuxArm64Archive :
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? ReleaseUpdates.MacArchive : null;

    internal static async Task<StableRelease?> CheckOnLaunchAsync(CancellationToken ct)
    {
        if (Channel != "stable" || Archive is not { } archive) return null;
        try { return await Releases.CheckAsync(Installed, archive, ct); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or OperationCanceledException)
        { return null; }
    }

    internal UpdatesWindow()
    {
        Title = "Music Sorter · Updates";
        Width = 590;
        Height = 248;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var done = new Button { Content = "Close" };
        done.Click += (_, _) => Close();
        _check.Click += async (_, _) => await LoadAsync();
        _install.Click += async (_, _) => await InstallAsync();
        _download.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(_target.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            { _detail.Text = "Could not open your browser. Open the Music Sorter releases page in GitHub."; }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _check, _download, _install, done } };
        Content = new StackPanel
        {
            Margin = new Thickness(22), Spacing = 16,
            Children =
            {
                new TextBlock { Text = $"Installed version {Installed.ToString(3)}", FontSize = 18 },
                _detail, _progress, buttons
            }
        };
        Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) => _closed.Cancel();
    }

    private async Task LoadAsync()
    {
        if (_busy || _closed.IsCancellationRequested) return;
        _busy = true;
        _check.IsEnabled = false;
        _install.IsVisible = false;
        _update = null;
        _manager = null;
        _target = ReleaseUpdates.ReleasesPage;
        _download.Content = "Open GitHub releases";
        _detail.Text = "Checking GitHub for the latest stable release…";
        try
        {
            if (Archive is not { } archive || Channel != "stable")
            {
                _detail.Text = "Automatic updates are available only in supported stable desktop builds. You can still view releases on GitHub.";
                return;
            }
            var release = await Releases.CheckAsync(Installed, archive, _closed.Token);
            if (release is null)
            {
                _detail.Text = "No newer compatible stable release is available.";
                return;
            }
            if (OperatingSystem.IsLinux())
            {
                _target = release.Archive.Download;
                _download.Content = $"Download {archive}";
                _detail.Text = $"Version {release.Version} is available. Verify SHA256SUMS.txt on the GitHub release, then extract into a fresh folder and start MusicSorter manually.";
                return;
            }
            _target = release.Page;
            _download.Content = "Open release downloads";
            var feed = OperatingSystem.IsWindows() ? "releases.win.json" : "releases.osx.json";
            if (release.Assets.ContainsKey(feed))
            {
                try
                {
                    var manager = new UpdateManager(new GithubSource(ReleaseUpdates.Repository, null, false));
                    if (manager.IsInstalled && await manager.CheckForUpdatesAsync() is { IsDowngrade: false } update)
                    {
                        var package = update.TargetFullRelease;
                        if (!_closed.IsCancellationRequested && package.PackageId == (OperatingSystem.IsWindows() ? "MusicSorter.Windows" : "MusicSorter.Mac") &&
                            package.Version.ToString() == release.Version.ToString(3) &&
                            release.MatchesManagedPackage(package.FileName, package.SHA256, package.Size))
                        {
                            _update = update;
                            _manager = manager;
                            _install.IsVisible = true;
                        }
                    }
                }
                catch (Exception) when (!_closed.IsCancellationRequested)
                {
                    // The release remains available in the browser when the managed feed cannot be verified.
                }
            }
            _detail.Text = _install.IsVisible
                ? $"Version {release.Version} is ready. Installation restarts the app."
                : $"Version {release.Version} is available on GitHub. Download the package there; this installation cannot safely apply it in-place.";
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or OperationCanceledException)
        {
            _detail.Text = "Could not check for updates. Your installed version has not changed.";
        }
        finally { _busy = false; _check.IsEnabled = true; }
    }

    private async Task InstallAsync()
    {
        if (_busy || _manager is not { } manager || _update is not { } update) return;
        _busy = true;
        _check.IsEnabled = _install.IsEnabled = false;
        _progress.Value = 0;
        _progress.IsVisible = true;
        _detail.Text = "Downloading and verifying the update…";
        try
        {
            // Validate the full package against the published GitHub asset, without applying unverified deltas.
            var full = new UpdateInfo(update.TargetFullRelease, false, null, []);
            await manager.DownloadUpdatesAsync(full, percent => Dispatcher.UIThread.Post(() =>
            {
                if (!_closed.IsCancellationRequested) _progress.Value = percent;
            }), _closed.Token);
            _closed.Token.ThrowIfCancellationRequested();
            _detail.Text = "Applying the verified update and restarting…";
            manager.ApplyUpdatesAndRestart(full);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (Exception)
        {
            _detail.Text = "The update could not be installed. Retry or open the GitHub release. The app did not bypass any system checks.";
        }
        finally
        {
            _busy = false;
            _check.IsEnabled = _install.IsEnabled = true;
            _progress.IsVisible = false;
        }
    }
}
