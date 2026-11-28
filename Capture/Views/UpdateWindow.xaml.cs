using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Capture.Services;
using WpfBrush = System.Windows.Media.Brush;
using WpfKey = System.Windows.Input.Key;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace Capture.Views;

public partial class UpdateWindow : Window
{
    private readonly IUpdateService _updateService;
    private readonly Func<bool> _isRecording;
    private readonly Action _exitApp;

    private UpdateCheckResult? _latestRelease;
    private CancellationTokenSource? _cts;
    private bool _isBusy;

    public UpdateWindow(IUpdateService updateService, Func<bool> isRecording, Action exitApp)
    {
        InitializeComponent();
        ThemeManager.ApplyWindowTitleBar(this);

        _updateService = updateService;
        _isRecording = isRecording;
        _exitApp = exitApp;

        var verStr = _updateService.GetCurrentVersionString();
        CurrentVersionBadge.Text = verStr;
        CurrentVersionLine.Text = $"현재 버전: {verStr}";

        Loaded += async (_, _) => await CheckForUpdateAsync();
        Closed += (_, _) =>
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        };
    }

    private static string CurrentExePath =>
        Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "Capture.exe";

    private async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        await CheckForUpdateAsync();
    }

    private async Task CheckForUpdateAsync()
    {
        if (_isBusy) return;
        _isBusy = true;

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        BtnCheckUpdate.IsEnabled = false;
        BtnInstallUpdate.Visibility = Visibility.Collapsed;
        UpdateProgressBar.Visibility = Visibility.Collapsed;
        UpdateStatusText.Visibility = Visibility.Visible;
        UpdateStatusText.Foreground = (WpfBrush)FindResource("BaeTextMuted");
        UpdateStatusText.Text = "최신 릴리스 확인 중...";

        try
        {
            var result = await _updateService.CheckForUpdateAsync(ct);
            _latestRelease = result;

            if (result.IsUpdateAvailable)
            {
                UpdateStatusText.Foreground = (WpfBrush)FindResource("BaeAccentFg");
                UpdateStatusText.Text = $"새 버전 {result.LatestTag}이 있습니다! (현재 {result.CurrentTag})";

                if (!string.IsNullOrEmpty(result.ExeDownloadUrl))
                    BtnInstallUpdate.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateStatusText.Foreground = (WpfBrush)FindResource("BaeSuccess");
                UpdateStatusText.Text = $"이미 최신 버전입니다. ({result.LatestTag})";
            }
        }
        catch (OperationCanceledException)
        {
            // 창 닫힘 등으로 취소됨
        }
        catch (Exception ex)
        {
            UpdateStatusText.Foreground = (WpfBrush)FindResource("BaeDanger");
            UpdateStatusText.Text = $"업데이트 확인 실패: {ex.Message}";
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
            _isBusy = false;
        }
    }

    private async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _latestRelease == null) return;

        if (_isRecording())
        {
            WpfMessageBox.Show(
                this,
                "화면 녹화가 진행 중입니다. 녹화를 중단한 뒤 업데이트해 주세요.",
                "Capture",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var exePath = CurrentExePath;
        if (!_updateService.CanWriteBesideExecutable(exePath))
        {
            WpfMessageBox.Show(
                this,
                "현재 실행 폴더에 쓰기 권한이 없어 자동 교체할 수 없습니다. GitHub 릴리즈 페이지를 열어드립니다.",
                "Capture",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            OpenUrl(_latestRelease.ReleasePageUrl);
            return;
        }

        _isBusy = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        BtnCheckUpdate.IsEnabled = false;
        BtnInstallUpdate.IsEnabled = false;
        UpdateProgressBar.Value = 0;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateStatusText.Visibility = Visibility.Visible;
        UpdateStatusText.Foreground = (WpfBrush)FindResource("BaeTextMuted");
        UpdateStatusText.Text = "다운로드 및 SHA-256 검증 중...";

        try
        {
            var progress = new Progress<double>(pct => UpdateProgressBar.Value = pct);
            var staged = await _updateService.DownloadAndVerifyUpdateAsync(_latestRelease, exePath, progress, ct);
            _updateService.LaunchSelfReplaceScript(exePath, staged);
            _exitApp();
        }
        catch (OperationCanceledException)
        {
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = "업데이트가 취소되었습니다.";
            BtnCheckUpdate.IsEnabled = true;
            BtnInstallUpdate.IsEnabled = true;
            _isBusy = false;
        }
        catch (Exception ex)
        {
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            UpdateStatusText.Foreground = (WpfBrush)FindResource("BaeDanger");
            UpdateStatusText.Text = $"업데이트 실패: {ex.Message}";
            BtnCheckUpdate.IsEnabled = true;
            BtnInstallUpdate.IsEnabled = true;
            _isBusy = false;
        }
    }

    private void OnOpenReleases(object sender, RoutedEventArgs e)
    {
        OpenUrl(_latestRelease?.ReleasePageUrl ?? UpdateService.ReleasesWebUrl);
    }

    private static void OpenUrl(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == WpfKey.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
