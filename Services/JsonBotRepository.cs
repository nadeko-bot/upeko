using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Serilog;
using upeko.Models;

namespace upeko.Services
{
    public class JsonBotRepository : IBotRepository
    {
        public bool RecoveredFromBackup { get; private set; }
        public bool LegacyListFailed { get; private set; }
        public IReadOnlyList<string> FailedImports => _failedImports;

        private readonly List<string> _failedImports = [];
        private const int MaxBackups = 5;

        private readonly string _legacyBotsJsonPath;

        private readonly string _configFilePath;

        private ConfigModel _config = new();

        public JsonBotRepository()
        {
            var myDocumentsFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

            // Get the application directory
            _configFilePath = Path.Combine(myDocumentsFolder, "upeko", "upeko.json");

            // Get the MyDocuments folder path
            var updaterFolder = Path.Combine(myDocumentsFolder, "NadekoBotUpdater");
            _legacyBotsJsonPath = Path.Combine(updaterFolder, "bots.json");

            // Initialize the config
            InitializeConfig();
        }

        private void InitializeConfig()
        {
            if (File.Exists(_configFilePath))
            {
                var config = TryLoadConfig(_configFilePath);
                if (config is not null)
                {
                    _config = config;
                    return;
                }

                Log.Warning("Primary config corrupted, attempting recovery from backups");
                for (var i = 1; i <= MaxBackups; i++)
                {
                    var backupPath = $"{_configFilePath}.bak.{i}";
                    var backupConfig = TryLoadConfig(backupPath);
                    if (backupConfig is not null)
                    {
                        _config = backupConfig;
                        RecoveredFromBackup = true;
                        Log.Information("Recovered config from backup {BackupPath}", backupPath);
                        SaveConfig();
                        return;
                    }
                }

                Log.Warning("All config backups failed, starting with fresh config");
            }

            // Check if bots.json exists in the NadekoBotUpdater folder
            if (File.Exists(_legacyBotsJsonPath))
            {
                try
                {
                    var json = File.ReadAllText(_legacyBotsJsonPath);
                    var botModels = JsonSerializer.Deserialize(json, SourceJsonSerializer.Default.ListBotModel);

                    // Create a new config with the imported bots
                    _config = new ConfigModel
                    {
                        Bots = botModels ?? new List<BotModel>()
                    };

                    // Migrate legacy bot data structure
                    if (_config.Bots.Count > 0)
                    {
                        MigrateLegacyBotData(_config.Bots);
                    }

                    // Save the new config
                    SaveConfig();

                    return;
                }
                catch (Exception ex)
                {
                    // If there's an error reading the file, continue to the next option
                    Log.Error(ex, "Error migrating legacy bots");
                    LegacyListFailed = true;
                }
            }

            // If no existing config is found, create a default one
            _config = new ConfigModel();
            SaveConfig();
        }

        private void MigrateLegacyBotData(List<BotModel> bots)
        {
            foreach (var bot in bots)
            {
                if (string.IsNullOrWhiteSpace(bot.PathUri) || !LegacyImport.HasLegacyData(bot.PathUri))
                    continue;

                try
                {
                    LegacyImport.Import(bot.PathUri);
                }
                catch (Exception ex)
                {
                    // The install of the bot tries the import again.
                    Log.Error(ex, "Error migrating bot at {BotPath}", bot.PathUri);
                    _failedImports.Add(bot.Name);
                }
            }
        }

        public ConfigModel GetConfig()
        {
            return _config;
        }

        public List<BotModel> GetBots()
        {
            return _config.Bots;
        }

        public void AddBot(BotModel bot)
        {
            if (bot.PathUri is null)
                return;

            if (!Directory.Exists(bot.PathUri))
                Directory.CreateDirectory(bot.PathUri);

            _config.Bots.Add(bot);
            SaveConfig();
        }

        public void UpdateBot(BotModel bot)
        {
            // Find the bot by Id and update it
            var existingBot = _config.Bots.FirstOrDefault(b => b.Guid == bot.Guid);
            if (existingBot != null)
            {
                var index = _config.Bots.IndexOf(existingBot);
                _config.Bots[index] = bot;
                SaveConfig();
            }
        }

        public void RemoveBot(BotModel bot)
        {
            _config.Bots.RemoveAll(b => b.Guid == bot.Guid);
            SaveConfig();
        }

        public void SaveConfig()
        {
            try
            {
                var directory = Path.GetDirectoryName(_configFilePath)!;
                if (!Directory.Exists(directory))
                    Directory.CreateDirectory(directory);

                var json = JsonSerializer.Serialize(_config, SourceJsonSerializer.Default.ConfigModel);
                var tempPath = _configFilePath + ".tmp";

                File.WriteAllText(tempPath, json);

                if (File.Exists(_configFilePath))
                    RotateBackups();

                File.Move(tempPath, _configFilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error saving config");
            }
        }

        private void RotateBackups()
        {
            try
            {
                var lastBackup = $"{_configFilePath}.bak.{MaxBackups}";
                if (File.Exists(lastBackup))
                    File.Delete(lastBackup);

                for (var i = MaxBackups - 1; i >= 1; i--)
                {
                    var src = $"{_configFilePath}.bak.{i}";
                    var dst = $"{_configFilePath}.bak.{i + 1}";
                    if (File.Exists(src))
                        File.Move(src, dst);
                }

                File.Copy(_configFilePath, $"{_configFilePath}.bak.1");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error rotating backups");
            }
        }

        private static ConfigModel? TryLoadConfig(string path)
        {
            if (!File.Exists(path))
                return null;

            try
            {
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize(json, SourceJsonSerializer.Default.ConfigModel);
            }
            catch
            {
                return null;
            }
        }
    }
}