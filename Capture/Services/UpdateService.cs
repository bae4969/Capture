using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Capture.Services;

/// <summary>
/// Strictly manual (user-initiated) update checker &amp; SHA-256 verified self-updater via GitHub Releases.
/// 백그라운드 또는 시작 시 자동 체크는 수행하지 않는다.
/// </summary>
public sealed class UpdateService : IUpdateService
{
    public const string RepoOwner = "bae4969";
    public const string RepoName = "Capture";
    public const string ReleaseAssetExeName = "Capture.exe";
    public const string ReleaseAssetChecksumName = "SHA256SUMS.txt";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesWebUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    public static string GetCurrentTag()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(UpdateService).Assembly;
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            var cleaned = infoVer.Trim();
            int plus = cleaned.IndexOf('+');
            if (plus >= 0) cleaned = cleaned[..plus];
            if (!string.IsNullOrWhiteSpace(cleaned))
                return cleaned.StartsWith('v') || cleaned.StartsWith('V') ? cleaned : $"v{cleaned}";
        }

        var v = asm.GetName().Version;
        if (v == null) return "v1.0.0";
        return $"v{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    public static Version GetCurrentVersion() => ParseVersion(GetCurrentTag());

    public string GetCurrentVersionString() => GetCurrentTag();

    public static Version ParseVersion(string tag)
    {
        var cleaned = tag.Trim().TrimStart('v', 'V');
        int dash = cleaned.IndexOf('-');
        if (dash >= 0) cleaned = cleaned[..dash];
        int plus = cleaned.IndexOf('+');
        if (plus >= 0) cleaned = cleaned[..plus];

        var parts = cleaned.Split('.');
        int major = parts.Length > 0 && int.TryParse(parts[0], out var m) ? m : 0;
        int minor = parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;
        int patch = parts.Length > 2 && int.TryParse(parts[2], out var p) ? p : 0;
        return new Version(major, minor, patch);
    }

    /// <summary>
    /// 현재 태그와 최신 릴리스 태그를 비교해 업데이트 가능 여부를 판정한다.
    /// 날짜 기반 태그(vYYYY.MM.DD-&lt;sha7&gt;)와 SemVer(v1.2.3)를 모두 지원한다.
    /// </summary>
    public static bool IsNewerRelease(string currentTag, string latestTag)
    {
        var curNorm = NormalizeTag(currentTag);
        var latNorm = NormalizeTag(latestTag);

        if (curNorm.Equals(latNorm, StringComparison.OrdinalIgnoreCase))
            return false;

        var curVer = ParseVersion(curNorm);
        var latVer = ParseVersion(latNorm);

        if (latVer > curVer) return true;
        if (latVer < curVer) return false;

        // 같은 날짜(또는 같은 숫자 버전)에서 커밋 SHA 접미사가 다른 후속 릴리스 감지
        // 예: v2026.05.05-03aa7c3 vs v2026.05.05-d093ac5
        var curSuffix = ExtractSuffix(curNorm);
        var latSuffix = ExtractSuffix(latNorm);
        if (!string.IsNullOrEmpty(latSuffix) &&
            !curSuffix.Equals(latSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string NormalizeTag(string tag)
    {
        var s = tag.Trim();
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        return s.TrimStart('v', 'V');
    }

    private static string ExtractSuffix(string normalizedTag)
    {
        int dash = normalizedTag.IndexOf('-');
        return dash >= 0 ? normalizedTag[(dash + 1)..] : string.Empty;
    }

    public static string? ParseSha256ForFile(string checksumText, string fileName)
    {
        foreach (var rawLine in checksumText.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 &&
                parts[0].Length == 64 &&
                parts[1].TrimStart('*').Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0].ToLowerInvariant();
            }
        }
        return null;
    }

    public static UpdateCheckResult ParseLatestReleaseJson(string json, string? currentTagOverride = null)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tag = root.TryGetProperty("tag_name", out var tagProp)
            ? tagProp.GetString() ?? "v1.0.0"
            : "v1.0.0";
        var htmlUrl = root.TryGetProperty("html_url", out var urlProp)
            ? urlProp.GetString() ?? ReleasesWebUrl
            : ReleasesWebUrl;

        string? exeUrl = null;
        string? checksumUrl = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? string.Empty : string.Empty;
                var dl = asset.TryGetProperty("browser_download_url", out var dlProp) ? dlProp.GetString() : null;
                if (name.Equals(ReleaseAssetExeName, StringComparison.OrdinalIgnoreCase))
                    exeUrl = dl;
                else if (name.Equals(ReleaseAssetChecksumName, StringComparison.OrdinalIgnoreCase))
                    checksumUrl = dl;
            }
        }

        var currentTag = currentTagOverride ?? GetCurrentTag();
        var currentVer = ParseVersion(currentTag);
        var latestVer = ParseVersion(tag);
        return new UpdateCheckResult(
            CurrentTag: currentTag,
            CurrentVersion: currentVer,
            LatestTag: tag,
            LatestVersion: latestVer,
            IsUpdateAvailable: IsNewerRelease(currentTag, tag),
            ReleasePageUrl: htmlUrl,
            ExeDownloadUrl: exeUrl,
            ChecksumDownloadUrl: checksumUrl);
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        using var client = CreateHttpClient();
        using var resp = await client.GetAsync(LatestReleaseApiUrl, ct);
        resp.EnsureSuccessStatusCode();

        var json = await resp.Content.ReadAsStringAsync(ct);
        return ParseLatestReleaseJson(json);
    }

    public bool CanWriteBesideExecutable(string exePath) => CanWriteBesideExecutableStatic(exePath);

    public static bool CanWriteBesideExecutableStatic(string exePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(exePath));
            if (string.IsNullOrEmpty(dir)) return false;
            var probe = Path.Combine(dir, $".capture_upd_probe_{Guid.NewGuid():N}.tmp");
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<string> DownloadAndVerifyUpdateAsync(
        UpdateCheckResult release,
        string currentExePath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.ExeDownloadUrl))
            throw new InvalidOperationException($"릴리스에 {ReleaseAssetExeName} 파일이 포함되어 있지 않습니다.");

        var fullExe = Path.GetFullPath(currentExePath);
        var dir = Path.GetDirectoryName(fullExe) ?? Environment.CurrentDirectory;
        var stagedPath = Path.Combine(dir, Path.GetFileName(fullExe) + ".new");

        try
        {
            using var client = CreateHttpClient();
            using var resp = await client.GetAsync(release.ExeDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(stagedPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;
                    if (totalBytes > 0)
                        progress?.Report(Math.Min(95.0, (double)readTotal / totalBytes * 95.0));
                }
            }

            // 릴리스에 SHA256SUMS.txt 가 함께 배포된 경우 무결성 검증
            if (!string.IsNullOrWhiteSpace(release.ChecksumDownloadUrl))
            {
                var checksumText = await client.GetStringAsync(release.ChecksumDownloadUrl, ct);
                var expectedHash = ParseSha256ForFile(checksumText, ReleaseAssetExeName);
                if (!string.IsNullOrEmpty(expectedHash))
                {
                    await using var fs = new FileStream(stagedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var actualBytes = await SHA256.HashDataAsync(fs, ct);
                    var actualHash = Convert.ToHexString(actualBytes).ToLowerInvariant();
                    if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"SHA-256 무결성 검증에 실패했습니다.\n기대값: {expectedHash}\n실제값: {actualHash}");
                }
            }

            progress?.Report(100.0);
            return stagedPath;
        }
        catch
        {
            try { if (File.Exists(stagedPath)) File.Delete(stagedPath); } catch { }
            throw;
        }
    }

    public void LaunchSelfReplaceScript(string currentExePath, string stagedNewExePath)
        => LaunchSelfReplaceScriptStatic(currentExePath, stagedNewExePath, Environment.ProcessId);

    public static void LaunchSelfReplaceScriptStatic(string currentExePath, string stagedNewExePath, int pid)
    {
        var fullExe = Path.GetFullPath(currentExePath);
        var fullNew = Path.GetFullPath(stagedNewExePath);
        var scriptPath = Path.Combine(Path.GetTempPath(), $"capture_update_{Guid.NewGuid():N}.cmd");

        // 현재 PID 종료 대기 → 파일 잠금 해제 지연 대비 move 재시도(최대 15회) → 새 EXE 실행 → 스크립트 자체 삭제
        // 비대화형(CreateNoWindow=true) 환경에서는 timeout 이 입력 리다이렉션 오류로 즉시 종료되므로 ping 으로 대기한다.
        var script = $"""
            @echo off
            chcp 65001 >nul
            :waitloop
            tasklist /FI "PID eq {pid}" 2>nul | find "{pid}" >nul
            if not errorlevel 1 (
                ping -n 2 127.0.0.1 >nul
                goto waitloop
            )
            set /a retry=0
            :moveloop
            move /Y "{fullNew}" "{fullExe}" >nul 2>&1
            if not errorlevel 1 goto launch
            set /a retry+=1
            if %retry% GEQ 15 goto cleanup
            ping -n 2 127.0.0.1 >nul
            goto moveloop
            :launch
            if exist "{fullExe}" start "" "{fullExe}"
            :cleanup
            del "%~f0"
            """;

        // Windows cmd.exe 는 chcp 65001 + LF(\n) 조합에서 파일 오프셋이 밀려 깨지므로 반드시 CRLF(\r\n) 로 저장한다.
        script = script.Replace("\r\n", "\n").Replace("\n", "\r\n");
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Capture", GetCurrentVersion().ToString(3)));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
