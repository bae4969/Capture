namespace Capture.Services;

public sealed record UpdateCheckResult(
    string CurrentTag,
    Version CurrentVersion,
    string LatestTag,
    Version LatestVersion,
    bool IsUpdateAvailable,
    string ReleasePageUrl,
    string? ExeDownloadUrl,
    string? ChecksumDownloadUrl);

/// <summary>
/// 수동 확인 전용 GitHub Releases 업데이트 검사·다운로드·SHA-256 검증·자체 교체 서비스.
/// </summary>
public interface IUpdateService
{
    string GetCurrentVersionString();
    Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default);
    bool CanWriteBesideExecutable(string exePath);
    Task<string> DownloadAndVerifyUpdateAsync(
        UpdateCheckResult release,
        string currentExePath,
        IProgress<double>? progress = null,
        CancellationToken ct = default);
    void LaunchSelfReplaceScript(string currentExePath, string stagedNewExePath);
}
