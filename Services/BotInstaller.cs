using System;
using System.IO;
using System.Linq;
using Serilog;

namespace upeko.Services
{
    /// <summary>
    /// An install error that has a text for the user. The caller makes the text on the UI thread,
    /// because the translations are resources of the app.
    /// </summary>
    public class InstallException(string textKey, Exception? cause, params object[] textArgs)
        : IOException($"{textKey}: {string.Join(", ", textArgs)}", cause)
    {
        public string TextKey { get; } = textKey;
        public object[] TextArgs { get; } = textArgs;
    }

    /// <summary>
    /// Replaces the folder of a bot with a new release. It only works with files, so it can run in the background.
    /// </summary>
    public static class BotInstaller
    {
        /// <summary>
        /// A file in .old-{botName}. It tells that the update that made this backup finished with all the data,
        /// and that no bot ran in the folder since then.
        /// </summary>
        private const string BackupMarkerName = ".upeko-backup";

        /// <summary>
        /// Replaces the install in <paramref name="botPath"/> with the new release, keeping the user's data folder
        /// but taking data/lib from the new release. The old install is kept as .old-{botName}.
        /// The new install is complete before the old one moves, so a failure or a killed upeko
        /// never leaves a bot with a part of its data.
        /// </summary>
        public static void Install(string releaseDir, string botPath, string botName)
        {
            if (!Directory.Exists(releaseDir))
                throw new InstallException("Error_Extract", null, Path.GetFileName(releaseDir));

            var parentDir = Path.GetDirectoryName(botPath)!;
            var backupPath = GetBackupPath(botPath, botName);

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

        /// <returns>The folder that gets the old install, and that an update deletes first.</returns>
        public static string GetBackupPath(string botPath, string botName)
        {
            var parentDir = Path.GetDirectoryName(botPath)!;
            var safeName = string.Join("_", botName.Split(Path.GetInvalidFileNameChars()));
            // GetFullPath: Windows drops a dot or a space at the end of a folder name.
            var backupPath = Path.GetFullPath(Path.Combine(parentDir, $".old-{safeName}"));

            // The user can select the backup itself as the bot folder, to go back to the previous version.
            return backupPath.Equals(botPath, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(parentDir, $".old-{Path.GetFileName(botPath)}")
                : backupPath;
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
                throw new InstallException("Error_LegacyImport", ex, ex.Message);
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
            throw new InstallException("Error_RollbackFailed", cause, cause.Message, swapPath);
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

        private static void CopyDirectory(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);

            foreach (var file in Directory.GetFiles(sourceDir))
                File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), true);

            foreach (var dir in Directory.GetDirectories(sourceDir))
                CopyDirectory(dir, Path.Combine(destinationDir, Path.GetFileName(dir)));
        }
    }
}
