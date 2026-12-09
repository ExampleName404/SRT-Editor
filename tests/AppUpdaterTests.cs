using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace SrtEditor.Tests;

internal static class AppUpdaterTests
{
    public static void Run()
    {
        VersionParsingAndComparison();
        ReleaseJsonParsing();
        CheckForUpdatesMockHttp();
        DownloadAndStageUpdate();
        SelfUpdateEligibilityAndCleanup();
        UpdaterScriptReplacesFileEndToEnd();
    }

    private static void VersionParsingAndComparison()
    {
        Check.True(AppUpdater.TryParseVersion("v1.1.35", out Version v1) && v1 == new Version(1, 1, 35),
            "TryParseVersion strips leading 'v' from tag names.");
        Check.True(AppUpdater.TryParseVersion("V2.0.1-beta.1+sha", out Version v2) && v2 == new Version(2, 0, 1),
            "TryParseVersion ignores prerelease and build metadata suffixes.");
        Check.True(AppUpdater.TryParseVersion("1.2", out Version v3) && v3 == new Version(1, 2, 0),
            "TryParseVersion normalizes two-part versions to three components.");
        Check.True(!AppUpdater.TryParseVersion("release-latest", out _),
            "TryParseVersion rejects non-numeric tags cleanly.");

        Check.True(AppUpdater.CompareVersions(new Version(1, 1), new Version(1, 1, 0)) == 0,
            "CompareVersions treats omitted build/revision numbers as zero.");
        Check.True(AppUpdater.IsNewerVersion(new Version(1, 1, 36), new Version(1, 1, 35)),
            "IsNewerVersion detects higher patch release versions.");
        Check.True(!AppUpdater.IsNewerVersion(new Version(1, 1, 35), new Version(1, 1, 35)),
            "IsNewerVersion returns false when candidate equals current version.");
    }

    private static void ReleaseJsonParsing()
    {
        const string sampleSha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string jsonPreferred = $$"""
            {
              "tag_name": "v1.1.40",
              "name": "SRT Editor 1.1.40",
              "body": "Быстрый фикс.",
              "html_url": "https://github.com/ExampleName404/SRT-Editor/releases/tag/v1.1.40",
              "draft": false,
              "prerelease": false,
              "assets": [
                {
                  "name": "SrtEditor-1.1.40.exe",
                  "size": 68000000,
                  "browser_download_url": "https://github.com/ExampleName404/SRT-Editor/releases/download/v1.1.40/SrtEditor-1.1.40.exe"
                },
                {
                  "name": "SrtEditor.exe",
                  "size": 68677669,
                  "digest": "sha256:{{sampleSha}}",
                  "browser_download_url": "https://github.com/ExampleName404/SRT-Editor/releases/download/v1.1.40/SrtEditor.exe"
                }
              ]
            }
            """;

        UpdateReleaseInfo? preferred = AppUpdater.ParseReleaseJson(jsonPreferred);
        Check.True(preferred is not null &&
                   preferred.TagName == "v1.1.40" &&
                   preferred.Version == new Version(1, 1, 40) &&
                   preferred.AssetName == "SrtEditor.exe" &&
                   preferred.AssetSizeBytes == 68677669 &&
                   preferred.ExpectedSha256 == sampleSha.ToUpperInvariant(),
            "ParseReleaseJson prioritizes SrtEditor.exe and parses SHA-256 digest metadata.");

        string jsonFallbackChecksum = """
            {
              "tag_name": "v1.1.41",
              "html_url": "https://github.com/ExampleName404/SRT-Editor/releases/tag/v1.1.41",
              "assets": [
                {
                  "name": "SrtEditor-win-x64.exe",
                  "size": 68123456,
                  "browser_download_url": "https://github.com/ExampleName404/SRT-Editor/releases/download/v1.1.41/SrtEditor-win-x64.exe"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://github.com/ExampleName404/SRT-Editor/releases/download/v1.1.41/SHA256SUMS.txt"
                }
              ]
            }
            """;

        UpdateReleaseInfo? fallback = AppUpdater.ParseReleaseJson(jsonFallbackChecksum);
        Check.True(fallback is not null &&
                   fallback.AssetName == "SrtEditor-win-x64.exe" &&
                   fallback.ChecksumAssetUrl is not null &&
                   fallback.ChecksumAssetUrl.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal),
            "ParseReleaseJson falls back to platform EXE asset and locates checksum files.");

        const string draftJson = """{"tag_name":"v1.1.99","draft":true,"prerelease":false,"assets":[]}""";
        const string prereleaseJson = """{"tag_name":"v1.1.99-rc1","draft":false,"prerelease":true,"assets":[]}""";
        Check.True(AppUpdater.ParseReleaseJson(draftJson) is null &&
                   AppUpdater.ParseReleaseJson(prereleaseJson) is null,
            "ParseReleaseJson ignores draft and prerelease GitHub entries.");

        string? gnuHash = AppUpdater.TryExtractSha256ForFile($"{sampleSha} *SrtEditor.exe\n", "SrtEditor.exe");
        string? bsdHash = AppUpdater.TryExtractSha256ForFile($"SHA256 (SrtEditor.exe) = {sampleSha}", "SrtEditor.exe");
        Check.True(gnuHash == sampleSha.ToUpperInvariant() && bsdHash == sampleSha.ToUpperInvariant(),
            "TryExtractSha256ForFile supports both GNU and BSD checksum formats.");

        const string nonVersionTagJson = """
            {
              "tag_name": "New",
              "name": "SRT Editor v1.1.38",
              "html_url": "https://github.com/ExampleName404/SRT-Editor/releases/tag/New",
              "assets": [
                {
                  "name": "SrtEditor-1.1.38.exe",
                  "size": 68698320,
                  "browser_download_url": "https://github.com/ExampleName404/SRT-Editor/releases/download/New/SrtEditor-1.1.38.exe"
                }
              ]
            }
            """;
        Check.True(AppUpdater.ParseReleaseJson(nonVersionTagJson) is null,
            "ParseReleaseJson determines release version strictly from tag_name.");
    }

    private static void CheckForUpdatesMockHttp()
    {
        string releaseJson = """
            {
              "tag_name": "v1.1.50",
              "html_url": "https://github.com/ExampleName404/SRT-Editor/releases/tag/v1.1.50",
              "body": "Новая версия!",
              "assets": [
                {
                  "name": "SrtEditor.exe",
                  "size": 68677669,
                  "browser_download_url": "https://github.com/ExampleName404/SRT-Editor/releases/download/v1.1.50/SrtEditor.exe"
                }
              ]
            }
            """;

        int callCount = 0;
        string? seenIfNoneMatch = null;
        using var handler = new StubHttpMessageHandler(request =>
        {
            callCount++;
            seenIfNoneMatch = request.Headers.IfNoneMatch.ToString();

            if (callCount == 1)
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"release-v1150\"");
                return response;
            }

            if (callCount == 2)
                return new HttpResponseMessage(HttpStatusCode.NotModified);

            if (callCount == 3)
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            if (callCount == 4)
                return new HttpResponseMessage(HttpStatusCode.Forbidden);

            throw new HttpRequestException("Simulated offline network error.");
        });
        using var client = new HttpClient(handler);

        UpdateCheckResult manualUpdate = AppUpdater.CheckForUpdatesAsync(
            isManual: true, CancellationToken.None, client, new Version(1, 1, 35)).GetAwaiter().GetResult();
        Check.True(manualUpdate.Status == UpdateCheckStatus.UpdateAvailable &&
                   !manualUpdate.FromCache &&
                   manualUpdate.Release?.Version == new Version(1, 1, 50) &&
                   EditorPreferences.ReadUpdateEtag() == "\"release-v1150\"",
            "Manual update check retrieves newer GitHub release and caches its ETag.");

        UpdateCheckResult cached304 = AppUpdater.CheckForUpdatesAsync(
            isManual: false, CancellationToken.None, client, new Version(1, 1, 35)).GetAwaiter().GetResult();
        Check.True(seenIfNoneMatch == "\"release-v1150\"" &&
                   cached304.Status == UpdateCheckStatus.UpdateAvailable &&
                   cached304.FromCache &&
                   cached304.Release?.TagName == "v1.1.50",
            "Automatic update check sends If-None-Match ETag and reuses cached JSON on 304 Not Modified.");

        callCount = 1;
        UpdateCheckResult upToDate = AppUpdater.CheckForUpdatesAsync(
            isManual: false, CancellationToken.None, client, new Version(1, 1, 50)).GetAwaiter().GetResult();
        Check.True(upToDate.Status == UpdateCheckStatus.UpToDate && upToDate.FromCache,
            "Update check reports UpToDate when installed version matches latest release.");

        UpdateCheckResult noReleases = AppUpdater.CheckForUpdatesAsync(
            isManual: true, CancellationToken.None, client, new Version(1, 1, 35)).GetAwaiter().GetResult();
        UpdateCheckResult rateLimited = AppUpdater.CheckForUpdatesAsync(
            isManual: true, CancellationToken.None, client, new Version(1, 1, 35)).GetAwaiter().GetResult();
        UpdateCheckResult networkError = AppUpdater.CheckForUpdatesAsync(
            isManual: true, CancellationToken.None, client, new Version(1, 1, 35)).GetAwaiter().GetResult();

        Check.True(noReleases.Status == UpdateCheckStatus.NoReleases &&
                   rateLimited.Status == UpdateCheckStatus.RateLimited &&
                   networkError.Status == UpdateCheckStatus.Error,
            "Update check translates 404, 403 rate limits, and network errors into distinct non-throwing statuses.");
    }

    private static void DownloadAndStageUpdate()
    {
        byte[] validPe = new byte[2048];
        validPe[0] = (byte)'M';
        validPe[1] = (byte)'Z';
        validPe[100] = 42;
        string validSha = Convert.ToHexString(SHA256.HashData(validPe));

        byte[] htmlPayload = Encoding.UTF8.GetBytes("<html>Not an EXE file</html>" + new string(' ', 2048));
        string wrongSha = new('F', 64);

        const string exeUrl = "https://github.com/ExampleName404/SRT-Editor/releases/download/v1.1.51/SrtEditor.exe";
        const string checksumUrl = "https://github.com/ExampleName404/SRT-Editor/releases/download/v1.1.51/SrtEditor.exe.sha256";
        const string badPeUrl = "https://github.com/ExampleName404/SRT-Editor/releases/download/v1.1.51/NotPe.exe";

        using var handler = new StubHttpMessageHandler(request =>
        {
            string url = request.RequestUri?.AbsoluteUri ?? "";
            if (url == exeUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(validPe)
                };
            }

            if (url == checksumUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{validSha}  SrtEditor.exe", Encoding.UTF8)
                };
            }

            if (url == badPeUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(htmlPayload)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);

        var releaseWithChecksum = new UpdateReleaseInfo(
            "v1.1.51",
            new Version(1, 1, 51),
            AppUpdater.ReleasesPageUrl,
            "v1.1.51",
            null,
            "SrtEditor.exe",
            exeUrl,
            validPe.Length,
            null,
            checksumUrl);

        double? lastPercent = null;
        var progress = new SyncProgress<UpdateDownloadProgress>(update => lastPercent = update.Percent);
        StagedAppUpdate staged = AppUpdater.DownloadAndStageUpdateAsync(
            releaseWithChecksum, progress, CancellationToken.None, client, minValidBytes: 1024).GetAwaiter().GetResult();

        Check.True(File.Exists(staged.StagedExecutablePath) &&
                   staged.Sha256Hex == validSha &&
                   lastPercent == 100.0 &&
                   Directory.GetFiles(AppPaths.UpdatesDirectory, "*.download").Length == 0,
            "DownloadAndStageUpdateAsync verifies PE header, SHA-256 checksum, and stages the update executable cleanly.");

        var mismatchedChecksumRelease = releaseWithChecksum with
        {
            ExpectedSha256 = wrongSha,
            ChecksumAssetUrl = null
        };
        bool rejectedMismatch = false;
        try
        {
            _ = AppUpdater.DownloadAndStageUpdateAsync(
                mismatchedChecksumRelease, null, CancellationToken.None, client, minValidBytes: 1024).GetAwaiter().GetResult();
        }
        catch (InvalidDataException)
        {
            rejectedMismatch = true;
        }
        Check.True(rejectedMismatch && Directory.GetFiles(AppPaths.UpdatesDirectory, "*.download").Length == 0,
            "DownloadAndStageUpdateAsync rejects checksum mismatches and cleans temporary download files.");

        var nonPeRelease = new UpdateReleaseInfo(
            "v1.1.52",
            new Version(1, 1, 52),
            AppUpdater.ReleasesPageUrl,
            "v1.1.52",
            null,
            "SrtEditor.exe",
            badPeUrl,
            htmlPayload.Length,
            null,
            null);
        bool rejectedHtml = false;
        try
        {
            _ = AppUpdater.DownloadAndStageUpdateAsync(
                nonPeRelease, null, CancellationToken.None, client, minValidBytes: 1024).GetAwaiter().GetResult();
        }
        catch (InvalidDataException)
        {
            rejectedHtml = true;
        }
        Check.True(rejectedHtml && Directory.GetFiles(AppPaths.UpdatesDirectory, "*.download").Length == 0,
            "DownloadAndStageUpdateAsync rejects HTML or non-PE payloads before staging.");
    }

    private static void SelfUpdateEligibilityAndCleanup()
    {
        Check.True(!AppUpdater.CanSelfUpdate(@"C:\Program Files\dotnet\dotnet.exe", out _),
            "CanSelfUpdate declines replacing dotnet.exe host processes.");

        string tempDir = Directory.CreateTempSubdirectory("SrtEditor-selfupdate-test-").FullName;
        try
        {
            string fakeExe = Path.Combine(tempDir, "SrtEditor.exe");
            File.WriteAllBytes(fakeExe, [(byte)'M', (byte)'Z']);
            Check.True(AppUpdater.CanSelfUpdate(fakeExe, out string? reason) && reason is null,
                "CanSelfUpdate accepts writable SrtEditor.exe locations.");

            string backupExe = fakeExe + ".old";
            File.WriteAllBytes(backupExe, [1, 2, 3]);
            Directory.CreateDirectory(AppPaths.UpdatesDirectory);
            File.WriteAllText(Path.Combine(AppPaths.UpdatesDirectory, "apply-update-test.ps1"), "# test");

            string script = AppUpdater.BuildUpdaterScript();
            Check.True(script.Contains("Wait-Process", StringComparison.Ordinal) &&
                       script.Contains("GetDirectoryName", StringComparison.Ordinal) &&
                       script.Contains("-LiteralPath", StringComparison.Ordinal) &&
                       script.Contains("Start-Process", StringComparison.Ordinal),
                "BuildUpdaterScript emits Windows PowerShell 5.1-safe Wait-Process, -LiteralPath swap, backup rollback, and relaunch logic.");

            AppUpdater.CleanupAfterUpdate(fakeExe);
            Check.True(!File.Exists(backupExe) && !Directory.Exists(AppPaths.UpdatesDirectory),
                "CleanupAfterUpdate removes leftover .old backups and temporary update files.");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void UpdaterScriptReplacesFileEndToEnd()
    {
        string tempRoot = Directory.CreateTempSubdirectory("SrtEditor-e2e-").FullName;
        try
        {
            string sourceDir = Path.Combine(tempRoot, "SRT Editor", "обновления");
            string targetDir = Path.Combine(tempRoot, "Тест [1]", "SRT Editor");
            Directory.CreateDirectory(sourceDir);
            Directory.CreateDirectory(targetDir);

            string sourceExe = Path.Combine(sourceDir, "SrtEditor-1.1.99.exe");
            string targetExe = Path.Combine(targetDir, "SrtEditor.exe");
            string logPath = Path.Combine(tempRoot, "SRT Editor", "update.log");
            string scriptPath = Path.Combine(sourceDir, "apply-update-test.ps1");

            File.WriteAllText(sourceExe, "NEW_BUILD", Encoding.ASCII);
            File.WriteAllText(targetExe, "OLD_BUILD", Encoding.ASCII);
            File.WriteAllText(scriptPath, AppUpdater.BuildUpdaterScript(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            ProcessStartInfo startInfo = AppUpdater.BuildApplyProcessStartInfo(
                scriptPath,
                currentPid: 999999,
                sourceExe,
                targetExe,
                logPath,
                noRelaunch: true);
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;

            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Failed to launch PowerShell updater test.");
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            bool exited = process.WaitForExit(15000);

            Check.True(exited && process.ExitCode == 0 && string.IsNullOrWhiteSpace(stderr),
                $"Updater PowerShell script executes cleanly without errors (exit={(exited ? process.ExitCode : -1)}, err='{stderr.Trim()}', out='{stdout.Trim()}').");
            Check.True(File.ReadAllText(targetExe, Encoding.ASCII) == "NEW_BUILD" &&
                       !File.Exists(sourceExe) &&
                       !File.Exists(targetExe + ".old") &&
                       !File.Exists(targetExe + ".new") &&
                       !File.Exists(scriptPath) &&
                       !File.Exists(logPath),
                "Updater PowerShell script replaces the target executable even with spaces, Cyrillic, and brackets in paths and cleans up all temporary files.");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
