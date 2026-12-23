using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using upeko.Models;

namespace upeko.Services
{
    public record DownloadResult(bool Success, bool Cancelled, string? Error)
    {
        public static DownloadResult Ok() => new(true, false, null);
        public static DownloadResult WasCancelled() => new(false, true, null);
        public static DownloadResult Failed(string error) => new(false, false, error);
    }

    /// <summary>
    /// Checks GitHub for NadekoBot releases and downloads and installs them.
    /// </summary>
    public class UpdateChecker
    {
        public static UpdateChecker Instance { get; } = new();

        private const string GitHubApiUrl = "https://api.github.com/repos/nadeko-bot/nadekobot/releases/latest";

        /// <summary>
        /// A file in .old-{botName}. It tells that the update that made this backup finished with all the data,
        /// and that no bot ran in the folder since then.
        /// </summary>
        private const string BackupMarkerName = ".upeko-backup";

        private static LocalizationService Loc => LocalizationService.Instance;

        private readonly HttpClient _httpClient;
        private Task<string?>? _checkTask;
        private CancellationTokenSource? _downloadCts;

        /// <summary>
        /// The latest available release from GitHub.
        /// </summary>
        public ReleaseModel? LatestRelease { get; private set; }

        /// <summary>
        /// The latest available version of the bot.
        /// </summary>
        public string LatestVersion
            => LatestRelease?.TagName?.TrimStart('v') ?? "1.0.0";

        /// <summary>
        /// Raised when a check finds a release that differs from the one known before.
        /// </summary>
        public event Action<ReleaseModel>? OnNewVersionFound;

        /// <summary>
        /// True while a bot is being downloaded. Only one download runs at a time.
        /// </summary>
        public bool IsDownloading => _downloadCts is not null;

        private UpdateChecker()
        {
            _httpClient = new HttpClient();
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Upeko-Bot-Updater");
        }

        /// <summary>
        /// Checks if a newer version is available for the specified current version.
        /// </summary>
        public bool IsUpdateAvailable(string? currentVersion)
        {
            if (currentVersion == null)
                return true;

            return VersionUtil.Compare(currentVersion, LatestVersion) < 0;
        }

        /// <summary>
        /// Checks for updates from GitHub API. Concurrent callers share one request.
        /// </summary>
        /// <returns>Null if successful, error message if failed.</returns>
        public Task<string?> CheckForUpdatesAsync()
        {
            if (_checkTask is { IsCompleted: false })
                return _checkTask;

            _checkTask = CheckForUpdatesCore();
            return _checkTask;
        }

        private async Task<string?> CheckForUpdatesCore()
        {
            try
            {
                using var response = await _httpClient.GetAsync(GitHubApiUrl);
                response.EnsureSuccessStatusCode();

                var newRelease = await response.Content.ReadFromJsonAsync(SourceJsonSerializer.Default.ReleaseModel);
                if (newRelease != null && (LatestRelease == null || LatestRelease.TagName != newRelease.TagName))
                {
                    LatestRelease = newRelease;
                    Log.Information("New NadekoBot version found: {Version}", newRelease.TagName);
                    OnNewVersionFound?.Invoke(newRelease);
                }

                Log.Information("Checked for NadekoBot updates, latest: {Version}", LatestVersion);
                return null;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to check for NadekoBot updates");
                return ex.Message;
            }
        }

        /// <summary>
        /// The release asset for this OS and architecture, if the latest release has one.
        /// </summary>
        public ReleaseAsset? FindAssetForThisPlatform()
        {
            var name = GetAssetName();
            return Array.Find(LatestRelease?.Assets ?? [],
                a => a.Name?.Equals(name, StringComparison.OrdinalIgnoreCase) == true);
        }

        private static string GetAssetName()
        {
            var os = PlatformSpecific.GetOS();
            var extension = os == "win" ? ".zip" : ".tar.gz";
            return $"nadeko-{os}-{PlatformSpecific.GetArchitecture()}{extension}";
        }

        public void CancelDownload()
        {
            _downloadCts?.Cancel();
        }

        /// <param name="beforeInstall">Runs after the download and extraction, before the bot folder is replaced.</param>
        public async Task<DownloadResult> DownloadAndInstallBotAsync(
            string botName,
            string botPath,
            Action<DownloadProgressInfo> onProgress,
            Func<Task>? beforeInstall = null)
        {
            if (string.IsNullOrWhiteSpace(botPath))
                throw new ArgumentNullException(nameof(botPath));

            if (_downloadCts is not null)
                return DownloadResult.Failed(Loc["Error_DownloadInProgress"]);

            _downloadCts = new CancellationTokenSource();
            var ct = _downloadCts.Token;
            string? tempDir = null;

            try
            {
                botPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(botPath));
                var parentDir = Path.GetDirectoryName(botPath);

                // The old install is moved next to the bot folder and deleted later,
                // so a bot in a drive root would take the whole drive with it.
                if (string.IsNullOrEmpty(parentDir))
                    return DownloadResult.Failed(Loc["Error_RootFolder"]);

                if (LatestRelease == null)
                {
                    var error = await CheckForUpdatesAsync();
                    if (error != null)
                        return DownloadResult.Failed(error);
                }

                if (LatestRelease?.Assets == null || LatestRelease.Assets.Length == 0)
                    return DownloadResult.Failed(Loc["Error_NoAssets"]);

                var os = PlatformSpecific.GetOS();
                var arch = PlatformSpecific.GetArchitecture();
                var assetName = GetAssetName();
                var asset = FindAssetForThisPlatform();

                if (asset == null || string.IsNullOrEmpty(asset.DownloadUrl))
                    return DownloadResult.Failed(string.Format(Loc["Error_NoAssetForPlatform"], assetName));

                var requiredBytes = DiskSpace.RequiredForInstall(asset.Size);
                var availableBytes = DiskSpace.GetAvailableBytes(botPath);
                if (availableBytes is not null && availableBytes < requiredBytes)
                {
                    return DownloadResult.Failed(string.Format(Loc["Error_NotEnoughSpace"],
                        DiskSpace.Format(requiredBytes), DiskSpace.Format(availableBytes.Value)));
                }

                Directory.CreateDirectory(parentDir);
                CleanupOrphanedTempDirs(parentDir);

                // Download and extract next to the bot folder, because Directory.Move
                // does not work across drives.
                tempDir = Path.Combine(parentDir, ".dl-" + Guid.NewGuid());
                Directory.CreateDirectory(tempDir);

                var downloadingText = string.Format(Loc["Progress_DownloadingVersion"], LatestRelease.TagName);
                var downloadPath = Path.Combine(tempDir, assetName);
                onProgress(new DownloadProgressInfo(0, 0, 0, null, null, downloadingText));

                await DownloadFileAsync(asset.DownloadUrl, downloadPath, downloadingText, onProgress, ct);

                onProgress(new DownloadProgressInfo(1, 0, 0, null, null, Loc["Progress_Extracting"]));

                var extractPath = Path.Combine(tempDir, "extract");
                Directory.CreateDirectory(extractPath);

                ct.ThrowIfCancellationRequested();

                if (os == "win")
                {
                    await Task.Run(() => ZipFile.ExtractToDirectory(downloadPath, extractPath), ct);
                }
                else
                {
                    var tarError = await ExtractTarGzAsync(downloadPath, extractPath, ct);
                    if (tarError is not null)
                        return DownloadResult.Failed(tarError);

                    PlatformSpecific.MakeExecutable(Path.Combine(extractPath, $"nadeko-{os}-{arch}", "NadekoBot"));
                }

                // Past this point the old install is touched, so the download can no longer be cancelled.
                ct.ThrowIfCancellationRequested();
                if (beforeInstall is not null)
                    await beforeInstall();
                onProgress(new DownloadProgressInfo(1, 0, 0, null, null, Loc["Progress_Installing"]));

                InstallExtractedRelease(Path.Combine(extractPath, $"nadeko-{os}-{arch}"), botPath, botName);

                CleanupTempDir(tempDir);
                return DownloadResult.Ok();
            }
            catch (OperationCanceledException)
            {
                CleanupTempDir(tempDir);
                return DownloadResult.WasCancelled();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to download or install NadekoBot to {BotPath}", botPath);
                CleanupTempDir(tempDir);
                return DownloadResult.Failed(ex.Message);
            }
            finally
            {
                _downloadCts?.Dispose();
                _downloadCts = null;
            }
        }

        private async Task DownloadFileAsync(
            string url,
            string downloadPath,
            string status,
            Action<DownloadProgressInfo> onProgress,
            CancellationToken ct)
        {
            using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(downloadPath, FileMode.Create, FileAccess.Write,
                FileShare.None, 81920, true);

            var buffer = new byte[81920];
            long totalBytesRead = 0;
            int bytesRead;

            var sw = Stopwatch.StartNew();
            double smoothedSpeed = 0;
            long lastReportBytes = 0;
            double lastReportTime = 0;
            const double emaAlpha = 0.3;
            const double updateIntervalSec = 0.5;
            const double warmupSec = 3.0;

            while ((bytesRead = await contentStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                totalBytesRead += bytesRead;

                var elapsed = sw.Elapsed.TotalSeconds;
                if (elapsed - lastReportTime < updateIntervalSec)
                    continue;

                var instantSpeed = (totalBytesRead - lastReportBytes) / (elapsed - lastReportTime);
                smoothedSpeed = smoothedSpeed == 0
                    ? instantSpeed
                    : emaAlpha * instantSpeed + (1 - emaAlpha) * smoothedSpeed;

                lastReportBytes = totalBytesRead;
                lastReportTime = elapsed;

                var progress = totalBytes.HasValue ? (double)totalBytesRead / totalBytes.Value : 0;

                double? eta = null;
                if (elapsed >= warmupSec && smoothedSpeed > 0 && totalBytes.HasValue)
                    eta = (totalBytes.Value - totalBytesRead) / smoothedSpeed;

                onProgress(new DownloadProgressInfo(progress, smoothedSpeed, totalBytesRead, totalBytes, eta, status));
            }
        }

        private static async Task<string?> ExtractTarGzAsync(string archivePath, string extractPath, CancellationToken ct)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "tar",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-xzf");
            psi.ArgumentList.Add(archivePath);
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(extractPath);

            using var process = Process.Start(psi)!;
            var error = await process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);

            return process.ExitCode == 0
                ? null
                : string.Format(Loc["Error_Extract"], error.Trim());
        }

        /// <summary>
        /// Replaces the install in <paramref name="botPath"/> with the new release, keeping the user's data folder
        /// but taking data/lib from the new release. The old install is kept as .old-{botName}.
        /// The new install is complete before the old one moves, so a failure or a killed upeko
        /// never leaves a bot with a part of its data.
        /// </summary>
        public static void InstallExtractedRelease(string releaseDir, string botPath, string botName)
        {
            if (!Directory.Exists(releaseDir))
                throw new DirectoryNotFoundException(string.Format(Loc["Error_Extract"], Path.GetFileName(releaseDir)));

            var parentDir = Path.GetDirectoryName(botPath)!;
            var safeName = string.Join("_", botName.Split(Path.GetInvalidFileNameChars()));
            // GetFullPath: Windows drops a dot or a space at the end of a folder name.
            var backupPath = Path.GetFullPath(Path.Combine(parentDir, $".old-{safeName}"));

            // The user can select the backup itself as the bot folder, to go back to the previous version.
            if (backupPath.Equals(botPath, StringComparison.OrdinalIgnoreCase))
                backupPath = Path.Combine(parentDir, $".old-{Path.GetFileName(botPath)}");

            // Holds the live install during the swap. Bot names are not unique, so it has the name of the folder.
            var swapPath = Path.Combine(parentDir, $".updating-{Path.GetFileName(botPath)}");

            if (Directory.Exists(swapPath) && !TryMoveBack(swapPath, botPath))
                KeepBackup(swapPath, backupPath);

            ImportLegacyData(botPath);

            if (Directory.Exists(backupPath))
            {
                if (CanDeleteBackup(backupPath, botPath))
                    Directory.Delete(backupPath, true);
                else
                    KeepBackup(backupPath, backupPath);
            }

            AddUserData(Path.Combine(botPath, "data"), releaseDir);

            if (!Directory.Exists(botPath))
            {
                Directory.Move(releaseDir, botPath);
                return;
            }

            Directory.Move(botPath, swapPath);
            try
            {
                Directory.Move(releaseDir, botPath);
            }
            catch (Exception ex)
            {
                RollBack(swapPath, botPath, ex);
                throw;
            }

            try
            {
                Directory.Move(swapPath, backupPath);
                File.WriteAllText(Path.Combine(backupPath, BackupMarkerName), string.Empty);
            }
            catch (Exception ex)
            {
                // The update itself is complete. The next one deals with the folder.
                Log.Warning(ex, "Could not finish the backup {BackupPath}", backupPath);
            }
        }

        /// <summary>
        /// The import at the first start of upeko fails when the bot of the old updater still runs.
        /// Without a new try, the update would install a bot without the user's data.
        /// </summary>
        private static void ImportLegacyData(string botPath)
        {
            // A bot in the folder itself is newer than the one in the system folder, and so is its data.
            var installed = File.Exists(Path.Combine(botPath, PlatformSpecific.GetExecutableName()));
            if (installed || !LegacyImport.HasLegacyData(botPath))
                return;

            try
            {
                LegacyImport.Import(botPath);
            }
            catch (Exception ex)
            {
                throw new IOException(string.Format(Loc["Error_LegacyImport"], ex.Message), ex);
            }
        }

        /// <summary>
        /// Copies the user's data over the data of the new release, except data/lib when the release has one:
        /// the user's copy may hold outdated libraries.
        /// </summary>
        private static void AddUserData(string userDataPath, string releaseDir)
        {
            if (!Directory.Exists(userDataPath))
                return;

            var newDataPath = Path.Combine(releaseDir, "data");
            var newLibPath = Path.Combine(newDataPath, "lib");
            var tempLibPath = Path.Combine(releaseDir, ".tmp-lib");
            var hasNewLib = Directory.Exists(newLibPath);
            if (hasNewLib)
                Directory.Move(newLibPath, tempLibPath);

            CopyDirectory(userDataPath, newDataPath);

            if (hasNewLib)
            {
                if (Directory.Exists(newLibPath))
                    Directory.Delete(newLibPath, true);
                Directory.Move(tempLibPath, newLibPath);
            }
        }

        private static void RollBack(string swapPath, string botPath, Exception cause)
        {
            Exception? rollbackError = null;
            try
            {
                if (TryMoveBack(swapPath, botPath))
                    return;
            }
            catch (Exception ex)
            {
                rollbackError = ex;
            }

            Log.Error(rollbackError, "Could not move {SwapPath} back to {BotPath}", swapPath, botPath);
            throw new IOException(string.Format(Loc["Error_RollbackFailed"], cause.Message, swapPath), cause);
        }

        /// <summary>
        /// Moves the live install back after a swap that did not finish.
        /// </summary>
        /// <returns>False when the bot folder has files, so it is not known which install is the right one.</returns>
        private static bool TryMoveBack(string swapPath, string botPath)
        {
            if (Directory.Exists(botPath))
            {
                if (Directory.EnumerateFileSystemEntries(botPath).Any())
                    return false;
                Directory.Delete(botPath);
            }

            Directory.Move(swapPath, botPath);
            Log.Information("Moved the previous install back to {BotPath}", botPath);
            return true;
        }

        /// <summary>
        /// Call this before a bot starts. The user can select a backup as the bot folder, and it is then live data.
        /// </summary>
        public static void RemoveBackupMarker(string botPath)
        {
            try
            {
                File.Delete(Path.Combine(botPath, BackupMarkerName));
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not delete the backup marker in {BotPath}", botPath);
            }
        }

        /// <summary>
        /// False when the backup possibly holds the only complete data of a bot.
        /// </summary>
        private static bool CanDeleteBackup(string backupPath, string botPath)
        {
            if (LegacyImport.HasLegacyData(backupPath) || LegacyImport.HasKeptData(backupPath))
                return false;

            // Without a data folder, the user possibly selected a folder with other files as the bot folder.
            var backupData = Path.Combine(backupPath, "data");
            if (!Directory.Exists(backupData))
                return Directory.EnumerateFileSystemEntries(backupPath).All(e => Path.GetFileName(e) == BackupMarkerName);

            // Upeko 1.3.0 and older copied the data after the swap and wrote no marker, so such a backup can come
            // from an update that failed. It can also belong to a different bot with the same name.
            if (!File.Exists(Path.Combine(backupPath, BackupMarkerName)))
                return false;

            foreach (var name in new[] { "creds.yml", "NadekoBot.db" })
            {
                if (HasContent(Path.Combine(backupData, name)) && !HasContent(Path.Combine(botPath, "data", name)))
                    return false;
            }

            return true;

            static bool HasContent(string path)
            {
                var file = new FileInfo(path);
                return file.Exists && file.Length > 0;
            }
        }

        /// <summary>
        /// Renames a backup to {backupPath}-kept-{n}, which upeko never deletes.
        /// </summary>
        private static void KeepBackup(string path, string backupPath)
        {
            var keptPath = LegacyImport.NextKeptPath(backupPath);
            Directory.Move(path, keptPath);
            Log.Warning("Not sure that every bot has the data of the previous install, so it stays in {KeptPath}", keptPath);
        }

        private static void CleanupTempDir(string? tempDir)
        {
            if (tempDir is null || !Directory.Exists(tempDir))
                return;
            try { Directory.Delete(tempDir, true); } catch { }
        }

        /// <summary>
        /// Removes download folders that a crash or a killed upeko left behind.
        /// </summary>
        private static void CleanupOrphanedTempDirs(string botsParentDir)
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(botsParentDir, ".dl-*"))
                    CleanupTempDir(dir);
            }
            catch { }
        }

        private static void CopyDirectory(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);

            foreach (var file in Directory.GetFiles(sourceDir))
                File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), true);

            foreach (var dir in Directory.GetDirectories(sourceDir))
                CopyDirectory(dir, Path.Combine(destinationDir, Path.GetFileName(dir)));
        }
    }

    public static class VersionUtil
    {
        /// <summary>
        /// Compares two "X.Y.Z" version strings; falls back to ordinal comparison when either does not parse.
        /// </summary>
        public static int Compare(string version1, string version2)
        {
            if (Version.TryParse(version1, out var v1) && Version.TryParse(version2, out var v2))
                return Normalize(v1).CompareTo(Normalize(v2));

            return string.Compare(version1, version2, StringComparison.Ordinal);
        }

        // Version treats "1.2.3" as lower than "1.2.3.0"; count missing parts as zero.
        private static Version Normalize(Version v)
            => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }
}
