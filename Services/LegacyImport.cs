using System;
using System.IO;
using System.Linq;
using Serilog;

namespace upeko.Services
{
    /// <summary>
    /// Moves the data of a bot from the old Windows updater, which kept the bot in a system folder,
    /// to the place where NadekoBot reads it now.
    /// </summary>
    public static class LegacyImport
    {
        /// <summary>
        /// True when a bot folder or a backup still holds data that was not imported.
        /// </summary>
        public static bool HasLegacyData(string folder)
            => Directory.Exists(LegacyDataPath(folder));

        /// <summary>
        /// True when an import set a data folder aside. An update does not copy it to the new install.
        /// </summary>
        public static bool HasKeptData(string folder)
            => Directory.EnumerateDirectories(folder, "data-kept-*").Any();

        /// <summary>
        /// Moves system/data, with system/creds.yml in it, to data. An existing data folder stays as data-kept-{n}.
        /// </summary>
        /// <exception cref="IOException">
        /// A program uses the files. The legacy data is then still in the system folder, and a new try is safe.
        /// </exception>
        public static void Import(string botPath)
        {
            var legacyDataPath = LegacyDataPath(botPath);
            var dataPath = Path.Combine(botPath, "data");

            CopyCreds(Path.Combine(botPath, "system", "creds.yml"), Path.Combine(legacyDataPath, "creds.yml"));

            string? keptPath = null;
            if (Directory.Exists(dataPath))
            {
                if (Directory.EnumerateFileSystemEntries(dataPath).Any())
                {
                    keptPath = NextKeptPath(dataPath);
                    Directory.Move(dataPath, keptPath);
                }
                else
                {
                    Directory.Delete(dataPath);
                }
            }

            try
            {
                Directory.Move(legacyDataPath, dataPath);
            }
            catch when (keptPath is not null)
            {
                Directory.Move(keptPath, dataPath);
                throw;
            }

            if (keptPath is not null)
                Log.Warning("The data folder from before the import stays in {KeptPath}", keptPath);

            DeleteLeftovers(botPath);
            Log.Information("Imported the data of the old updater in {BotPath}", botPath);
        }

        /// <returns>{path}-kept-{n}, with the first number that is free.</returns>
        public static string NextKeptPath(string path)
        {
            var n = 1;
            while (Directory.Exists($"{path}-kept-{n}"))
                n++;

            return $"{path}-kept-{n}";
        }

        private static string LegacyDataPath(string folder)
            => Path.Combine(folder, "system", "data");

        // A copy, not a move: when the import fails later, the old updater can still start its bot.
        private static void CopyCreds(string source, string target)
        {
            if (!File.Exists(source))
                return;

            if (File.Exists(target))
            {
                if (File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(target)))
                    return;

                File.Copy(target, target + ".bak", true);
            }

            var tempPath = target + ".tmp";
            File.Copy(source, tempPath, true);
            File.Move(tempPath, target, true);
        }

        private static void DeleteLeftovers(string botPath)
        {
            try
            {
                foreach (var shortcut in Directory.GetFiles(botPath, "*.lnk"))
                    File.Delete(shortcut);

                Directory.Delete(Path.Combine(botPath, "system"), true);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not delete the files of the old updater in {BotPath}", botPath);
            }
        }
    }
}
