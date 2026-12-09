using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SrtEditor;

internal enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    NoReleases,
    RateLimited,
    Error
}

internal sealed record UpdateReleaseInfo(
    string TagName,
    Version Version,
    string ReleaseUrl,
    string? ReleaseName,
    string? Notes,
    string? AssetName,
    string? AssetDownloadUrl,
    long? AssetSizeBytes,
    string? ExpectedSha256,
    string? ChecksumAssetUrl);

internal sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    Version CurrentVersion,
    UpdateReleaseInfo? Release,
    string Message,
    bool FromCache = false);

internal readonly record struct UpdateDownloadProgress(string Message, double? Percent);

internal sealed record StagedAppUpdate(
    UpdateReleaseInfo Release,
    string StagedExecutablePath,
    string Sha256Hex);

internal static class AppUpdater
{
    internal const string GitHubOwner = "ExampleName404";
    internal const string GitHubRepo = "SRT-Editor";
    internal const string LatestReleaseApiUrl = $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/releases/latest";
    internal const string ReleasesPageUrl = $"https://github.com/{GitHubOwner}/{GitHubRepo}/releases";
    internal const long MinimumValidExecutableBytes = 1024 * 1024;
    private const long MaxChecksumBytes = 64 * 1024;
    private const int BytesPerMebibyte = 1024 * 1024;
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(15);

    private static readonly HttpClient Http = CreateHttpClient();

    internal static bool DisableAutomaticChecksForTests { get; set; }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            Timeout = TimeSpan.FromMinutes(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SrtEditor/1.1");
        return client;
    }

    internal static Version GetCurrentVersion()
    {
        var assembly = typeof(App).Assembly;
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParseVersion(informational, out Version parsed))
            return parsed;

        if (assembly.GetName().Version is { } assemblyVersion)
            return NormalizeVersion(assemblyVersion);

        return new Version(1, 1, 0);
    }

    internal static string GetCurrentVersionDisplay() => GetCurrentVersion().ToString();

    internal static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
            cleaned = cleaned[1..].TrimStart();

        int plusIndex = cleaned.IndexOf('+');
        if (plusIndex >= 0)
            cleaned = cleaned[..plusIndex];

        int dashIndex = cleaned.IndexOf('-');
        if (dashIndex >= 0)
            cleaned = cleaned[..dashIndex];

        if (string.IsNullOrWhiteSpace(cleaned) || !Version.TryParse(cleaned, out Version? parsed))
            return false;

        version = NormalizeVersion(parsed);
        return true;
    }

    internal static Version NormalizeVersion(Version version) =>
        version.Revision > 0
            ? new Version(version.Major, version.Minor, Math.Max(0, version.Build), version.Revision)
            : new Version(version.Major, version.Minor, Math.Max(0, version.Build));

    internal static int CompareVersions(Version left, Version right)
    {
        int cmp = left.Major.CompareTo(right.Major);
        if (cmp != 0)
            return cmp;

        cmp = left.Minor.CompareTo(right.Minor);
        if (cmp != 0)
            return cmp;

        cmp = Math.Max(0, left.Build).CompareTo(Math.Max(0, right.Build));
        if (cmp != 0)
            return cmp;

        return Math.Max(0, left.Revision).CompareTo(Math.Max(0, right.Revision));
    }

    internal static bool IsNewerVersion(Version candidate, Version current) => CompareVersions(candidate, current) > 0;

    internal static UpdateReleaseInfo? ParseReleaseJson(string json) =>
        TryParseReleaseJson(json, out UpdateReleaseInfo? release, out _) ? release : null;

    internal static bool TryParseReleaseJson(string json, out UpdateReleaseInfo? release, out string? errorMessage)
    {
        release = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            errorMessage = "GitHub вернул пустой ответ о релизе.";
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errorMessage = "GitHub вернул неожиданный формат сведений о релизе.";
                return false;
            }

            if ((TryGetBoolean(root, "draft", out bool draft) && draft) ||
                (TryGetBoolean(root, "prerelease", out bool prerelease) && prerelease))
            {
                errorMessage = "Последний релиз на GitHub помечен как черновик или пререлиз.";
                return false;
            }

            string? tagName = TryGetString(root, "tag_name");
            if (string.IsNullOrWhiteSpace(tagName) || !TryParseVersion(tagName, out Version version))
            {
                errorMessage = "Не удалось разобрать сведения о последнем релизе GitHub.";
                return false;
            }

            string? rawHtmlUrl = TryGetString(root, "html_url");
            string releaseUrl = IsHttpsUrl(rawHtmlUrl) ? rawHtmlUrl! : ReleasesPageUrl;
            string? releaseName = TryGetString(root, "name");
            string? notes = TryGetString(root, "body");

            var exeAssets = new List<CandidateAsset>();
            var checksumAssets = new List<(string Name, string Url)>();

            if (root.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object)
                        continue;

                    string? name = TryGetString(asset, "name");
                    string? url = TryGetString(asset, "browser_download_url");
                    if (string.IsNullOrWhiteSpace(name) || !IsHttpsUrl(url))
                        continue;

                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        long? size = asset.TryGetProperty("size", out JsonElement sizeEl) && sizeEl.TryGetInt64(out long parsedSize)
                            ? parsedSize
                            : null;
                        string? sha256 = ParseDigestSha256(TryGetString(asset, "digest"));
                        exeAssets.Add(new CandidateAsset(name, url!, size, sha256));
                    }
                    else if (IsChecksumAssetName(name))
                    {
                        checksumAssets.Add((name, url!));
                    }
                }
            }

            CandidateAsset? selectedExe = SelectBestExecutableAsset(exeAssets, version.ToString());
            string? checksumUrl = selectedExe is not null
                ? SelectChecksumAssetUrl(checksumAssets, selectedExe.Name)
                : null;

            release = new UpdateReleaseInfo(
                tagName.Trim(),
                version,
                releaseUrl,
                releaseName,
                notes,
                selectedExe?.Name,
                selectedExe?.Url,
                selectedExe?.Size,
                selectedExe?.Sha256,
                checksumUrl);
            errorMessage = null;
            return true;
        }
        catch (JsonException)
        {
            errorMessage = "GitHub вернул некорректный JSON ответа.";
            return false;
        }
    }

    internal static string? TryExtractSha256ForFile(string checksumText, string fileName)
    {
        if (string.IsNullOrWhiteSpace(checksumText))
            return null;

        string targetName = Path.GetFileName(fileName);
        var lines = checksumText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string line in lines)
        {
            if (!line.Contains(targetName, StringComparison.OrdinalIgnoreCase))
                continue;

            string? hex = ExtractSha256Hex(line);
            if (hex is not null)
                return hex;
        }

        if (lines.Length == 1)
            return ExtractSha256Hex(lines[0]);

        return null;
    }

    internal static async Task<UpdateCheckResult> CheckForUpdatesAsync(
        bool isManual,
        CancellationToken cancellationToken,
        HttpClient? httpClient = null,
        Version? currentVersionOverride = null)
    {
        Version currentVersion = currentVersionOverride ?? GetCurrentVersion();
        HttpClient client = httpClient ?? Http;

        string? cachedEtag = isManual ? null : EditorPreferences.ReadUpdateEtag();
        string? cachedJson = isManual ? null : EditorPreferences.ReadCachedUpdateReleaseJson();
        bool sendConditional = !isManual && !string.IsNullOrWhiteSpace(cachedEtag) && !string.IsNullOrWhiteSpace(cachedJson);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            AddGitHubApiHeaders(request);
            if (sendConditional)
                request.Headers.TryAddWithoutValidation("If-None-Match", cachedEtag);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ApiTimeout);

            using HttpResponseMessage response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotModified && cachedJson is not null)
            {
                if (TryParseReleaseJson(cachedJson, out UpdateReleaseInfo? cachedRelease, out _) && cachedRelease is not null)
                    return BuildResultFromRelease(currentVersion, cachedRelease, fromCache: true);

                // Cached payload was malformed or outdated; refresh once cleanly without ETag.
                EditorPreferences.SaveUpdateCache(null, null);
                return await CheckForUpdatesAsync(isManual: true, cancellationToken, httpClient, currentVersionOverride)
                    .ConfigureAwait(false);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NoReleases,
                    currentVersion,
                    null,
                    "На GitHub пока нет опубликованных релизов.");
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.RateLimited,
                    currentVersion,
                    null,
                    "Превышен лимит запросов GitHub API. Попробуйте позже или откройте релизы в браузере.");
            }

            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!TryParseReleaseJson(json, out UpdateReleaseInfo? release, out string? parseError) || release is null)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Error,
                    currentVersion,
                    null,
                    parseError ?? "Не удалось разобрать сведения о последнем релизе GitHub.");
            }

            string? responseEtag = response.Headers.ETag?.ToString();
            EditorPreferences.SaveUpdateCache(responseEtag, json);
            return BuildResultFromRelease(currentVersion, release, fromCache: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Error,
                currentVersion,
                null,
                "Превышено время ожидания ответа от GitHub.");
        }
        catch (HttpRequestException exception)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Error,
                currentVersion,
                null,
                $"Не удалось проверить обновления. {exception.Message}");
        }
        catch (JsonException)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Error,
                currentVersion,
                null,
                "GitHub вернул некорректный JSON ответа.");
        }
    }

    internal static bool CanSelfUpdate(string? processPath, out string? reason)
    {
        if (string.IsNullOrWhiteSpace(processPath))
        {
            reason = "Не удалось определить путь к текущему исполняемому файлу.";
            return false;
        }

        string fileName = Path.GetFileName(processPath);
        if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("testhost.exe", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("vstest.console.exe", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Автозамена доступна только при запуске собранного portable-файла SrtEditor.exe.";
            return false;
        }

        if (!File.Exists(processPath))
        {
            reason = "Текущий файл SrtEditor.exe не найден на диске.";
            return false;
        }

        string? directory = Path.GetDirectoryName(processPath);
        if (string.IsNullOrEmpty(directory))
        {
            reason = "Не удалось определить каталог программы.";
            return false;
        }

        string probePath = Path.Combine(directory, $".srt-update-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            using (File.Create(probePath, bufferSize: 1, FileOptions.DeleteOnClose))
            {
            }

            reason = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            reason = $"Папка «{directory}» защищена от записи ({exception.Message}). Скачайте релиз вручную.";
            return false;
        }
    }

    internal static async Task<StagedAppUpdate> DownloadAndStageUpdateAsync(
        UpdateReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken,
        HttpClient? httpClient = null,
        long minValidBytes = MinimumValidExecutableBytes)
    {
        if (string.IsNullOrWhiteSpace(release.AssetDownloadUrl) || !IsHttpsUrl(release.AssetDownloadUrl))
            throw new InvalidOperationException("В этом релизе нет прямой HTTPS-ссылки на файл SrtEditor.exe.");

        HttpClient client = httpClient ?? Http;
        string? expectedSha256 = release.ExpectedSha256;
        if (expectedSha256 is null && IsHttpsUrl(release.ChecksumAssetUrl) && release.AssetName is { } assetName)
            expectedSha256 = await TryFetchExpectedSha256Async(client, release.ChecksumAssetUrl!, assetName, cancellationToken).ConfigureAwait(false);

        Directory.CreateDirectory(AppPaths.UpdatesDirectory);
        string safeVersion = SanitizeFileToken(release.Version.ToString());
        string tempPath = Path.Combine(AppPaths.UpdatesDirectory, $"SrtEditor-{safeVersion}-{Guid.NewGuid():N}.download");
        string stagedPath = Path.Combine(AppPaths.UpdatesDirectory, $"SrtEditor-{safeVersion}.exe");
        bool ownsTemp = false;

        try
        {
            progress?.Report(new UpdateDownloadProgress($"Подключение к загрузке v{release.Version}…", null));

            using var request = new HttpRequestMessage(HttpMethod.Get, release.AssetDownloadUrl);
            request.Headers.Accept.ParseAdd("application/octet-stream");
            using HttpResponseMessage response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long? contentLength = response.Content.Headers.ContentLength ?? release.AssetSizeBytes;
            long totalRead = 0;
            byte[] headerBytes = new byte[2];
            int headerRead = 0;
            byte[] buffer = new byte[128 * 1024];

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: buffer.Length,
                useAsync: true))
            {
                ownsTemp = true;
                await using Stream input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

                while (true)
                {
                    int read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    if (headerRead < 2)
                    {
                        int take = Math.Min(2 - headerRead, read);
                        Array.Copy(buffer, 0, headerBytes, headerRead, take);
                        headerRead += take;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    hasher.AppendData(buffer, 0, read);
                    totalRead += read;

                    if (contentLength is > 0 and long totalBytes)
                    {
                        double percent = Math.Clamp(100.0 * totalRead / totalBytes, 0.0, 100.0);
                        progress?.Report(new UpdateDownloadProgress(
                            $"Скачивание SrtEditor v{release.Version}: {FormatMebibytes(totalRead)} / {FormatMebibytes(totalBytes)} МиБ ({percent:0}%)",
                            percent));
                    }
                    else
                    {
                        progress?.Report(new UpdateDownloadProgress(
                            $"Скачивание SrtEditor v{release.Version}: {FormatMebibytes(totalRead)} МиБ",
                            null));
                    }
                }
            }

            if (totalRead < minValidBytes)
                throw new InvalidDataException($"Скачанный файл слишком мал ({totalRead} байт).");

            if (release.AssetSizeBytes is > 0 and long expectedSize && totalRead != expectedSize)
                throw new InvalidDataException($"Размер загруженного файла ({totalRead}) не совпадает с ожидаемым ({expectedSize}).");

            if (headerRead < 2 || headerBytes[0] != (byte)'M' || headerBytes[1] != (byte)'Z')
                throw new InvalidDataException("Загруженный файл не является корректным исполняемым файлом Windows (.exe).");

            string actualSha256 = Convert.ToHexString(hasher.GetHashAndReset());
            if (expectedSha256 is not null &&
                !string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Контрольная сумма SHA-256 загруженного файла не совпадает с релизом GitHub.");
            }

            progress?.Report(new UpdateDownloadProgress("Проверка файла завершена, подготовка перезапуска…", 100.0));
            File.Move(tempPath, stagedPath, overwrite: true);
            ownsTemp = false;

            return new StagedAppUpdate(release, stagedPath, actualSha256);
        }
        finally
        {
            if (ownsTemp)
                TryDeleteFile(tempPath);
        }
    }

    internal static string BuildUpdaterScript() =>
        """
        param(
            [int]$ParentPid,
            [string]$SourceExe,
            [string]$TargetExe,
            [string]$LogPath = '',
            [switch]$NoRelaunch
        )
        $ErrorActionPreference = 'Stop'
        $backupExe = "$TargetExe.old"
        $stagedExe = "$TargetExe.new"
        $targetDir = [System.IO.Path]::GetDirectoryName($TargetExe)
        $replaced = $false
        $lastError = ''

        try {
            try {
                Wait-Process -Id $ParentPid -Timeout 30 -ErrorAction SilentlyContinue
            }
            catch {
            }

            for ($attempt = 0; $attempt -lt 75; $attempt++) {
                try {
                    if (Test-Path -LiteralPath $backupExe) {
                        Remove-Item -LiteralPath $backupExe -Force -ErrorAction SilentlyContinue
                    }
                    if (Test-Path -LiteralPath $stagedExe) {
                        Remove-Item -LiteralPath $stagedExe -Force -ErrorAction SilentlyContinue
                    }

                    Copy-Item -LiteralPath $SourceExe -Destination $stagedExe -Force
                    if (Test-Path -LiteralPath $TargetExe) {
                        Move-Item -LiteralPath $TargetExe -Destination $backupExe -Force
                    }
                    Move-Item -LiteralPath $stagedExe -Destination $TargetExe -Force
                    $replaced = $true
                    break
                }
                catch {
                    $lastError = $_.Exception.Message
                    if (-not (Test-Path -LiteralPath $TargetExe) -and (Test-Path -LiteralPath $backupExe)) {
                        try { Move-Item -LiteralPath $backupExe -Destination $TargetExe -Force -ErrorAction SilentlyContinue } catch {}
                    }
                    if (Test-Path -LiteralPath $stagedExe) {
                        Remove-Item -LiteralPath $stagedExe -Force -ErrorAction SilentlyContinue
                    }
                    Start-Sleep -Milliseconds 200
                }
            }

            if ($replaced) {
                Remove-Item -LiteralPath $SourceExe -Force -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath $backupExe -Force -ErrorAction SilentlyContinue
                if (-not [string]::IsNullOrWhiteSpace($LogPath) -and (Test-Path -LiteralPath $LogPath)) {
                    Remove-Item -LiteralPath $LogPath -Force -ErrorAction SilentlyContinue
                }
                if (-not $NoRelaunch) {
                    if ([string]::IsNullOrEmpty($targetDir)) {
                        Start-Process -FilePath $TargetExe
                    }
                    else {
                        Start-Process -FilePath $TargetExe -WorkingDirectory $targetDir
                    }
                }
            }
        }
        catch {
            $lastError = $_.Exception.Message
        }

        if (-not $replaced -and -not [string]::IsNullOrWhiteSpace($LogPath)) {
            try {
                $logDir = [System.IO.Path]::GetDirectoryName($LogPath)
                if (-not [string]::IsNullOrEmpty($logDir) -and -not (Test-Path -LiteralPath $logDir)) {
                    [System.IO.Directory]::CreateDirectory($logDir) | Out-Null
                }
                $entry = "[{0}] Update replace failed ({1} -> {2}): {3}`r`n" -f ([DateTimeOffset]::Now.ToString('O')), $SourceExe, $TargetExe, $lastError
                [System.IO.File]::AppendAllText($LogPath, $entry, [System.Text.UTF8Encoding]::new($false))
            }
            catch {
            }
        }

        if (-not [string]::IsNullOrEmpty($PSCommandPath)) {
            Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
        }
        """;

    internal static ProcessStartInfo BuildApplyProcessStartInfo(
        string scriptPath,
        int currentPid,
        string sourceExePath,
        string targetExePath,
        string logPath,
        bool noRelaunch = false)
    {
        string powershellPath = ResolvePowerShellExecutable();
        var startInfo = new ProcessStartInfo(powershellPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-WindowStyle");
        startInfo.ArgumentList.Add("Hidden");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-ParentPid");
        startInfo.ArgumentList.Add(currentPid.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-SourceExe");
        startInfo.ArgumentList.Add(sourceExePath);
        startInfo.ArgumentList.Add("-TargetExe");
        startInfo.ArgumentList.Add(targetExePath);
        startInfo.ArgumentList.Add("-LogPath");
        startInfo.ArgumentList.Add(logPath);
        if (noRelaunch)
            startInfo.ArgumentList.Add("-NoRelaunch");
        return startInfo;
    }

    internal static void LaunchApplyScript(StagedAppUpdate staged, int currentPid, string targetExePath)
    {
        if (!File.Exists(staged.StagedExecutablePath))
            throw new FileNotFoundException("Подготовленный файл обновления не найден.", staged.StagedExecutablePath);

        Directory.CreateDirectory(AppPaths.UpdatesDirectory);
        string scriptPath = Path.Combine(AppPaths.UpdatesDirectory, $"apply-update-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(scriptPath, BuildUpdaterScript(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        ProcessStartInfo startInfo = BuildApplyProcessStartInfo(
            scriptPath,
            currentPid,
            staged.StagedExecutablePath,
            targetExePath,
            AppPaths.UpdateLogPath);

        using Process? process = Process.Start(startInfo);
        if (process is null)
            throw new InvalidOperationException("Не удалось запустить фоновый сценарий обновления.");
    }

    internal static void CleanupAfterUpdate(string? currentProcessPath = null)
    {
        try
        {
            string? exePath = currentProcessPath ?? Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                TryDeleteFile(exePath + ".old");
                TryDeleteFile(exePath + ".new");
            }

            _ = AppPaths.ClearUpdateCache();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static UpdateCheckResult BuildResultFromRelease(
        Version currentVersion,
        UpdateReleaseInfo release,
        bool fromCache)
    {
        if (IsNewerVersion(release.Version, currentVersion))
        {
            string message = release.AssetDownloadUrl is not null
                ? $"Доступна новая версия {release.Version} (текущая {currentVersion})."
                : $"На GitHub вышла версия {release.Version} (ручная загрузка на странице релиза).";
            return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, currentVersion, release, message, fromCache);
        }

        return new UpdateCheckResult(
            UpdateCheckStatus.UpToDate,
            currentVersion,
            release,
            $"У вас установлена актуальная версия {currentVersion}.",
            fromCache);
    }

    private static async Task<string?> TryFetchExpectedSha256Async(
        HttpClient client,
        string checksumUrl,
        string assetName,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ApiTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, checksumUrl);
            using HttpResponseMessage response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxChecksumBytes)
                return null;

            string text = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return text.Length <= MaxChecksumBytes ? TryExtractSha256ForFile(text, assetName) : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
    }

    private sealed record CandidateAsset(string Name, string Url, long? Size, string? Sha256);

    private static CandidateAsset? SelectBestExecutableAsset(List<CandidateAsset> assets, string versionText)
    {
        if (assets.Count == 0)
            return null;

        foreach (CandidateAsset asset in assets)
        {
            if (asset.Name.Equals("SrtEditor.exe", StringComparison.OrdinalIgnoreCase))
                return asset;
        }

        foreach (CandidateAsset asset in assets)
        {
            if (asset.Name.StartsWith("SrtEditor", StringComparison.OrdinalIgnoreCase) &&
                (asset.Name.Contains("win-x64", StringComparison.OrdinalIgnoreCase) ||
                 asset.Name.Contains("x64", StringComparison.OrdinalIgnoreCase) ||
                 asset.Name.Contains(versionText, StringComparison.OrdinalIgnoreCase)))
            {
                return asset;
            }
        }

        foreach (CandidateAsset asset in assets)
        {
            if (asset.Name.StartsWith("SrtEditor", StringComparison.OrdinalIgnoreCase))
                return asset;
        }

        return assets.Count == 1 ? assets[0] : null;
    }

    private static string? SelectChecksumAssetUrl(List<(string Name, string Url)> checksumAssets, string exeName)
    {
        string exactName = exeName + ".sha256";
        foreach ((string name, string url) in checksumAssets)
        {
            if (name.Equals(exactName, StringComparison.OrdinalIgnoreCase))
                return url;
        }

        foreach ((string name, string url) in checksumAssets)
        {
            if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase))
                return url;
        }

        return checksumAssets.Count > 0 ? checksumAssets[0].Url : null;
    }

    private static bool IsChecksumAssetName(string name) =>
        name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase);

    private static string? ParseDigestSha256(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
            return null;

        string trimmed = digest.Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[7..].Trim();

        return IsSha256Hex(trimmed) ? trimmed.ToUpperInvariant() : null;
    }

    private static string? ExtractSha256Hex(string line)
    {
        for (int index = 0; index <= line.Length - 64; index++)
        {
            if (index > 0 && IsHexChar(line[index - 1]))
                continue;

            int end = index + 64;
            if (end < line.Length && IsHexChar(line[end]))
                continue;

            string candidate = line.Substring(index, 64);
            if (IsSha256Hex(candidate))
                return candidate.ToUpperInvariant();
        }

        return null;
    }

    private static bool IsSha256Hex(string text)
    {
        if (text.Length != 64)
            return false;

        foreach (char ch in text)
        {
            if (!IsHexChar(ch))
                return false;
        }

        return true;
    }

    private static bool IsHexChar(char ch) =>
        (ch >= '0' && ch <= '9') ||
        (ch >= 'a' && ch <= 'f') ||
        (ch >= 'A' && ch <= 'F');

    private static void AddGitHubApiHeaders(HttpRequestMessage request)
    {
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
    }

    private static string? TryGetString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool TryGetBoolean(JsonElement obj, string propertyName, out bool result)
    {
        result = false;
        if (!obj.TryGetProperty(propertyName, out JsonElement prop))
            return false;

        if (prop.ValueKind == JsonValueKind.True)
        {
            result = true;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.False)
        {
            result = false;
            return true;
        }

        return false;
    }

    private static bool IsHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        uri.Scheme == Uri.UriSchemeHttps;

    private static string FormatMebibytes(long bytes) =>
        $"{bytes / (double)BytesPerMebibyte:0.0}";

    private static string SanitizeFileToken(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' ? ch : '_');
        return sb.Length > 0 ? sb.ToString() : "latest";
    }

    private static string ResolvePowerShellExecutable()
    {
        string systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (!string.IsNullOrEmpty(systemDir))
        {
            string fullPath = Path.Combine(systemDir, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (File.Exists(fullPath))
                return fullPath;
        }

        return "powershell.exe";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
