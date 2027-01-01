using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using upeko.Models;
using upeko.Services;

namespace upeko.ViewModels;

public partial class BotViewModel : ViewModelBase, IDisposable
{
    private const string CredsGuideUrl = "https://docs.nadeko.bot/creds-guide/";

    private readonly BotModel _bot = null!;
    private bool _isDownloading;
    private Process? _process;
    private int _avatarLoad;
    private bool _disposed;
    private readonly DispatcherTimer _logTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private int _shownLogVersion;
    private DateTime? _normalExitAt;

    public BotModel Bot => _bot;
    public BotListViewModel Parent { get; } = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsReady), nameof(IsMissing), nameof(ShowStartStop),
        nameof(CanUpdate), nameof(CanChangePath), nameof(StatusText), nameof(UpdateButtonText),
        nameof(IsUpdateAvailable), nameof(IsBotDownloaded), nameof(ShowTokenNeeded))]
    private MainActivityState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangePath))]
    private bool _isProgressVisible;

    /// <summary>
    /// True while the files of the bot are replaced. A change to them now would get lost.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveToken))]
    private bool _isInstalling;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private string _progressTitle = string.Empty;

    [ObservableProperty]
    private string _progressDetail = string.Empty;

    [ObservableProperty]
    private string _progressPercent = "0%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateButtonText))]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    private string? _diskSpaceInfo;

    [ObservableProperty]
    private bool _isEditingName;

    [ObservableProperty]
    private string _editedName = string.Empty;

    [ObservableProperty]
    private string _downloadSpeed = string.Empty;

    [ObservableProperty]
    private string _downloadEta = string.Empty;

    [ObservableProperty]
    private string _downloadBytes = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatar))]
    private Bitmap? _avatarImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLog))]
    private string _logText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveToken))]
    private string _tokenInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTokenError))]
    private string? _tokenError;

    /// <summary>
    /// True when NadekoBot would stop at once because creds.yml has no token.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTokenNeeded))]
    private bool _needsToken;

    private string _savedToken = string.Empty;

    public string BotPath
    {
        get => Bot.PathUri ?? string.Empty;
        set
        {
            _bot.PathUri = value;
            Parent.UpdateBot(_bot);
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExecutablePath));
        }
    }

    public string Name => Bot.Name;
    public string DisplayInitial => string.IsNullOrEmpty(Name) ? "?" : Name[..1].ToUpper();
    public bool HasAvatar => AvatarImage is not null;
    public string ExecutablePath => Path.Combine(BotPath, PlatformSpecific.GetExecutableName());
    public bool IsRunning => State == MainActivityState.Running;
    public bool IsReady => State == MainActivityState.Runnable || State == MainActivityState.Updatable;
    public bool IsMissing => State == MainActivityState.Downloadable;
    public bool ShowStartStop => IsRunning || IsReady;
    public bool CanUpdate => IsUpdateAvailable;
    public bool CanChangePath => !IsRunning && !IsProgressVisible;
    public bool IsUpdateAvailable => IsBotDownloaded && UpdateChecker.Instance.IsUpdateAvailable(Bot?.Version);
    public bool IsBotDownloaded => !string.IsNullOrWhiteSpace(Bot?.Version);
    public bool CanSaveToken => !IsInstalling && !string.IsNullOrWhiteSpace(TokenInput) && TokenInput.Trim() != _savedToken;
    public bool HasTokenError => TokenError is not null;
    public bool ShowTokenNeeded => NeedsToken && IsReady;
    public bool HasLog => LogText.Length > 0;

    /// <summary>
    /// What the bot wrote to stdout and stderr since its last start.
    /// </summary>
    public BotOutput Output { get; } = new();
    public string UpdateButtonText => IsCheckingForUpdates ? Loc["BotView_Checking"] : IsUpdateAvailable ? Loc["BotView_UpdateButton"] : Loc["BotView_CheckUpdates"];

    public string StatusText => State switch
    {
        MainActivityState.Running => Loc["Status_Running"],
        MainActivityState.Runnable => Loc["Status_Ready"],
        MainActivityState.Updatable => Loc["Status_UpdateAvailable"],
        MainActivityState.Downloadable => Loc["Status_NotDownloaded"],
        _ => Loc["Status_Unknown"]
    };

    public string? Version => Bot?.Version;

    /// <summary>
    /// Completes when the version of the installed bot is read. Until then, State comes from the saved version.
    /// </summary>
    public Task VersionLoaded { get; } = Task.CompletedTask;

    public BotViewModel()
    {
        _logTimer.Tick += (_, _) => FlushLog();
        UpdateChecker.Instance.OnNewVersionFound += OnNewVersionFound;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    public BotViewModel(BotListViewModel parent, BotModel model) : this()
    {
        _bot = model;
        Parent = parent;
        UpdateCurrentActivity();
        RefreshToken();
        _ = LoadAvatarAsync();
        VersionLoaded = ReloadVersionFromPathAsync();
        _ = InitAsync();
    }

    public void Dispose()
    {
        _disposed = true;
        _logTimer.Stop();
        UpdateChecker.Instance.OnNewVersionFound -= OnNewVersionFound;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        AvatarImage?.Dispose();
        AvatarImage = null;
    }

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(UpdateButtonText));
        OnPropertyChanged(nameof(Loc));
        _ = UpdateDiskSpaceInfoAsync();
    }

    private void OnNewVersionFound(ReleaseModel release)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateCurrentActivity();
            OnPropertyChanged(nameof(IsUpdateAvailable));
            OnPropertyChanged(nameof(CanUpdate));
            OnPropertyChanged(nameof(UpdateButtonText));
            _ = UpdateDiskSpaceInfoAsync();
        });
    }

    private async Task InitAsync()
    {
        await VersionLoaded;
        if (UpdateChecker.Instance.LatestRelease is null)
            await UpdateChecker.Instance.CheckForUpdatesAsync();
        await UpdateDiskSpaceInfoAsync();
    }

    [RelayCommand]
    private void GoBack()
    {
        Parent?.RemoveNavigation();
    }

    /// <summary>
    /// True from the choice of the bots to resume until the first try to start this one.
    /// </summary>
    public bool IsResumePending { get; set; }

    [RelayCommand]
    private void StartBot()
    {
        // The resume of the last session can reach a bot that the user deleted in the meantime.
        if (_disposed || !IsReady)
            return;

        if (IsBlockedByInstall())
            return;

        IsResumePending = false;

        if (!File.Exists(ExecutablePath))
        {
            _ = ReloadVersionFromPathAsync();
            return;
        }

        if (!CredsFile.CanStart(BotPath))
        {
            RefreshToken();
            Parent.ShowToast(Loc["BotView_TokenNeeded"], ToastKind.Error);
            Parent.ShowDetail(this);
            return;
        }

        Log.Information("Starting bot {BotName}", Bot.Name);
        var psi = new ProcessStartInfo
        {
            FileName = ExecutablePath,
            WorkingDirectory = BotPath,
            UseShellExecute = false,
            // The output goes to the Log card. Without this, Windows opens a console window for the bot.
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // NadekoBot waits for a key press after some fatal errors when its input is a console.
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["PATH"] = PlatformSpecific.GetToolSearchPath();

        Output.Clear();
        FlushLog();
        BotInstaller.RemoveBackupMarker(BotPath);

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                Output.Add(e.Data, fromStandardError: false);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                Output.Add(e.Data, fromStandardError: true);
        };

        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.StandardInput.Close();
        }
        catch (Exception ex)
        {
            process.Dispose();
            Log.Error(ex, "Failed to start bot {BotName}", Bot.Name);
            Parent.ShowToast(string.Format(Loc["Toast_StartFailed"], Name, ex.Message), ToastKind.Error);
            return;
        }

        _process = process;
        _normalExitAt = null;
        _bot.WasRunning = true;
        LeftoverBot.Remember(_bot, process);
        Parent.UpdateBot(_bot);
        UpdateCurrentActivity();

        _logTimer.Start();
        _ = WatchProcessAsync(process);
    }

    /// <summary>
    /// True, with a message to the user, while an install replaces the folder of this bot.
    /// IsInstalling is not enough: another bot in the list can have the same folder.
    /// </summary>
    private bool IsBlockedByInstall()
    {
        if (!UpdateChecker.Instance.IsInstallingTo(BotPath))
            return false;

        Parent.ShowToast(Loc["Toast_InstallRunning"]);
        return true;
    }

    private async Task WatchProcessAsync(Process process)
    {
        try
        {
            // WaitForExitAsync also waits for the end of the output. A child process of the bot can keep
            // the output open after the bot exits, so wait for the exit itself first.
            var exited = new TaskCompletionSource();
            process.Exited += (_, _) => exited.TrySetResult();
            if (process.HasExited)
                exited.TrySetResult();
            await exited.Task;

            using var lastLines = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await process.WaitForExitAsync(lastLines.Token); }
            catch (OperationCanceledException) { }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Lost track of bot process {BotName}", Bot.Name);
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            FlushLog();

            // Stop and exit clear _process themselves; only an exit nobody asked for gets here.
            if (_process != process)
                return;

            int? exitCode = null;
            try { exitCode = process.ExitCode; } catch { }

            _process = null;
            // Code 0 is a normal stop, for example with the .die command. A bot that failed or was killed
            // starts again the next time upeko opens.
            if (exitCode == 0)
            {
                _normalExitAt = DateTime.UtcNow;
                _bot.WasRunning = false;
                Parent.UpdateBot(_bot);
            }
            UpdateCurrentActivity();

            var error = Output.LastError;
            Log.Warning("Bot {BotName} exited on its own with code {ExitCode}. Last error: {Error}", Bot.Name, exitCode, error);
            Parent.ShowToast(error is null
                    ? string.Format(Loc["Toast_BotExited"], Name)
                    : string.Format(Loc["Toast_BotExitedWithError"], Name, error),
                ToastKind.Error);
        });

        process.Dispose();
    }

    /// <summary>
    /// Shows the new output lines. Runs on a timer, so a bot that writes many lines does not flood the UI.
    /// </summary>
    private void FlushLog()
    {
        var version = Output.Version;
        if (version != _shownLogVersion)
        {
            _shownLogVersion = version;
            LogText = Output.Text;
        }

        if (_process is null)
            _logTimer.Stop();
    }

    [RelayCommand]
    private async Task CopyLog()
    {
        var clipboard = TopLevel.GetTopLevel(App.MainWindow)?.Clipboard;
        if (clipboard is null)
            return;

        await clipboard.SetTextAsync(Output.Text);
        Parent.ShowToast(Loc["Toast_LogCopied"], ToastKind.Success);
    }

    [RelayCommand]
    private void StopBot()
    {
        if (!IsRunning)
            return;

        Log.Information("Stopping bot {BotName}", Bot.Name);
        _bot.WasRunning = false;
        Parent.UpdateBot(_bot);
        KillProcess();
        UpdateCurrentActivity();
    }

    /// <summary>
    /// Stops the bot because upeko is quitting. WasRunning stays set, so the bot starts again
    /// the next time upeko opens.
    /// </summary>
    public void StopForExit()
    {
        if (_isDownloading)
            UpdateChecker.Instance.CancelDownload();

        if (!IsRunning)
            return;

        Log.Information("Stopping bot {BotName} because upeko is exiting", Bot.Name);
        KillProcess();
        UpdateCurrentActivity();
    }

    /// <summary>
    /// The system can stop the bot before it tells upeko about the shutdown. That looks like a normal stop.
    /// </summary>
    public void KeepRunningAfterSystemShutdown(DateTime requestedAt)
    {
        if (_normalExitAt is not { } exitAt || requestedAt - exitAt > TimeSpan.FromSeconds(30))
            return;

        Log.Information("Bot {BotName} stopped just before the system shutdown, so it starts again next time", Bot.Name);
        _bot.WasRunning = true;
        Parent.UpdateBot(_bot);
    }

    /// <summary>
    /// Stops the bot and any download before the instance is removed from upeko.
    /// </summary>
    public void PrepareForRemoval()
    {
        if (_isDownloading)
            UpdateChecker.Instance.CancelDownload();

        if (IsRunning)
            StopBot();

        Dispose();
    }

    private void KillProcess()
    {
        var process = _process;
        _process = null;
        try { process?.Kill(entireProcessTree: true); }
        catch (Exception ex) { Log.Warning(ex, "Failed to kill bot process {BotName}", Bot.Name); }
    }

    [RelayCommand]
    private async Task UpdateBot()
    {
        if (!IsUpdateAvailable && IsBotDownloaded)
            await CheckForUpdatesAsync();
        else
            await DownloadAndInstallBotAsync();
    }

    [RelayCommand]
    private Task DownloadBot() => DownloadAndInstallBotAsync();

    [RelayCommand]
    private Task WhatsNew() => Parent.ShowChangelogFor(this);

    [RelayCommand]
    private void CancelDownload()
    {
        Log.Information("Cancelling download for {BotName}", Bot.Name);
        UpdateChecker.Instance.CancelDownload();
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (string.IsNullOrWhiteSpace(BotPath) || IsBlockedByInstall())
            return;

        var dataFolder = Path.Combine(BotPath, "data");
        TryOpen(Directory.Exists(dataFolder) ? dataFolder : BotPath);
    }

    [RelayCommand]
    private void OpenCreds()
    {
        if (string.IsNullOrWhiteSpace(BotPath) || IsBlockedByInstall())
            return;

        var credsFile = Path.Combine(BotPath, "data", "creds.yml");
        var credsExampleFile = Path.Combine(BotPath, "data", "creds_example.yml");
        try
        {
            if (!File.Exists(credsFile))
            {
                if (!File.Exists(credsExampleFile))
                {
                    Parent.ShowToast(Loc["Toast_CredsMissing"], ToastKind.Error);
                    return;
                }

                File.Copy(credsExampleFile, credsFile);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to create creds.yml for {BotName}", Bot.Name);
            Parent.ShowToast(string.Format(Loc["Toast_OpenFailed"], ex.Message), ToastKind.Error);
            return;
        }

        TryOpen(Path.GetFullPath(credsFile), notepadFallback: true);
    }

    private void TryOpen(string path, bool notepadFallback = false)
    {
        try
        {
            PlatformSpecific.Open(path);
        }
        catch (Exception ex) when (notepadFallback && OperatingSystem.IsWindows() && ex is Win32Exception)
        {
            // Windows has no program for .yml files by default.
            Process.Start("notepad.exe", $"\"{path}\"")?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to open {Path}", path);
            Parent.ShowToast(string.Format(Loc["Toast_OpenFailed"], ex.Message), ToastKind.Error);
        }
    }

    /// <summary>
    /// Reads the token again, because the user can also change it in creds.yml.
    /// </summary>
    public void RefreshToken()
    {
        _savedToken = string.Empty;
        if (!IsBotDownloaded || string.IsNullOrWhiteSpace(BotPath))
        {
            TokenInput = string.Empty;
            NeedsToken = false;
            OnPropertyChanged(nameof(CanSaveToken));
            return;
        }

        try
        {
            _savedToken = CredsFile.ReadToken(BotPath).Token;
            NeedsToken = !CredsFile.CanStart(BotPath);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read creds.yml of {BotName}", Bot.Name);
            NeedsToken = false;
        }

        TokenInput = _savedToken;
        TokenError = null;
        OnPropertyChanged(nameof(CanSaveToken));
    }

    partial void OnTokenInputChanged(string value) => TokenError = null;

    [RelayCommand]
    private void SaveToken()
    {
        var token = TokenInput.Trim();
        if (token.Length == 0 || token == _savedToken || IsBlockedByInstall())
            return;

        if (!CredsFile.LooksLikeToken(token))
        {
            TokenError = Loc["BotView_TokenInvalid"];
            return;
        }

        try
        {
            CredsFile.WriteToken(BotPath, token);
        }
        catch (FileNotFoundException)
        {
            Parent.ShowToast(Loc["Toast_CredsMissing"], ToastKind.Error);
            return;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to save the token of {BotName}", Bot.Name);
            Parent.ShowToast(string.Format(Loc["Toast_TokenSaveFailed"], ex.Message), ToastKind.Error);
            return;
        }

        Log.Information("Saved a new token for {BotName}", Bot.Name);
        RefreshToken();
        Parent.ShowToast(IsRunning ? Loc["Toast_TokenSavedRestart"] : Loc["Toast_TokenSaved"], ToastKind.Success);
    }

    [RelayCommand]
    private void OpenTokenGuide() => Parent.Main.OpenUrlCommand.Execute(CredsGuideUrl);

    [RelayCommand]
    private async Task BrowsePath()
    {
        if (!CanChangePath)
            return;

        var topLevel = TopLevel.GetTopLevel(App.MainWindow);
        if (topLevel == null) return;

        var start = Directory.Exists(BotPath)
            ? await topLevel.StorageProvider.TryGetFolderFromPathAsync(BotPath)
            : null;

        var result = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc["BotView_SelectBotPath"],
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });

        if (result.Count == 0)
            return;

        var path = result[0].Path.LocalPath;
        if (path == BotPath)
            return;

        BotPath = path;
        Log.Information("Changed path of {BotName} to {BotPath}", Bot.Name, path);
        await ReloadVersionFromPathAsync();
        await UpdateDiskSpaceInfoAsync();
    }

    [RelayCommand]
    private async Task ChangeAvatar()
    {
        var topLevel = TopLevel.GetTopLevel(App.MainWindow);
        if (topLevel == null) return;

        var result = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc["BotView_SelectAvatarImage"],
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc["BotView_ImageFiles"])
                {
                    Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp" }
                }
            }
        });

        if (result.Count > 0)
        {
            _bot.IconUri = new Uri(result[0].Path.LocalPath).ToString();
            Parent?.UpdateBot(Bot);
            await LoadAvatarAsync();
        }
    }

    private async Task LoadAvatarAsync()
    {
        var load = ++_avatarLoad;
        var old = AvatarImage;
        AvatarImage = null;
        old?.Dispose();

        var iconUri = Bot.IconUri;
        if (string.IsNullOrWhiteSpace(iconUri))
            return;

        Bitmap? bitmap = null;
        try
        {
            // A large picture takes long enough to decode to hold up the window at startup.
            bitmap = await Task.Run(() =>
            {
                var path = new Uri(iconUri).LocalPath;
                if (!File.Exists(path))
                    return null;

                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, 160);
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not load avatar for {BotName}", Bot.Name);
        }

        // Another picture was chosen, or the bot was removed, while this one was decoded.
        if (load != _avatarLoad || _disposed)
        {
            bitmap?.Dispose();
            return;
        }

        AvatarImage = bitmap;
    }

    [RelayCommand]
    private void ShowDeleteModal()
    {
        Parent?.RequestDelete(this);
    }

    [RelayCommand]
    private void EditName()
    {
        EditedName = Name;
        IsEditingName = true;
    }

    [RelayCommand]
    private void SaveName()
    {
        var newName = EditedName.Trim();
        if (!string.IsNullOrWhiteSpace(newName) && newName != Name)
        {
            _bot.Name = newName;
            Parent.UpdateBot(_bot);
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(DisplayInitial));
        }

        IsEditingName = false;
    }

    [RelayCommand]
    private void CancelEditName()
    {
        EditedName = Name;
        IsEditingName = false;
    }

    public async Task ReloadVersionFromPathAsync()
    {
        if (string.IsNullOrWhiteSpace(BotPath))
            return;

        var savedVersion = Bot.Version;
        if (!File.Exists(ExecutablePath))
        {
            Bot.Version = null;
            OnVersionRead(savedVersion);
            return;
        }

        var exe = ExecutablePath;
        try
        {
            var version = await Task.Run(async () =>
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--version",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                });

                if (p is null) return null;

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    var info = await p.StandardOutput.ReadToEndAsync(cts.Token);
                    await p.WaitForExitAsync(cts.Token);
                    return string.IsNullOrWhiteSpace(info) ? null : info.Trim();
                }
                catch (OperationCanceledException)
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                    throw;
                }
            });

            Bot.Version = version;
            if (version is not null)
                Log.Information("Detected bot version {Version} for {BotName}", version, Bot.Name);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read the version of {BotName}", Bot.Name);
            Bot.Version = null;
        }

        OnVersionRead(savedVersion);
    }

    private void OnVersionRead(string? savedVersion)
    {
        // The saved version sets the state at the next startup, before the version is read again.
        if (Bot.Version != savedVersion)
            Parent?.UpdateBot(_bot);

        OnPropertyChanged(nameof(Version));
        OnPropertyChanged(nameof(IsUpdateAvailable));
        OnPropertyChanged(nameof(CanUpdate));
        UpdateCurrentActivity();
        RefreshToken();
    }

    private void UpdateCurrentActivity()
    {
        if (_process != null)
            State = MainActivityState.Running;
        else if (!IsBotDownloaded)
            State = MainActivityState.Downloadable;
        else if (IsUpdateAvailable)
            State = MainActivityState.Updatable;
        else
            State = MainActivityState.Runnable;
    }

    private async Task CheckForUpdatesAsync()
    {
        IsCheckingForUpdates = true;
        try
        {
            var error = await UpdateChecker.Instance.CheckForUpdatesAsync();
            UpdateCurrentActivity();
            OnPropertyChanged(nameof(UpdateButtonText));
            OnPropertyChanged(nameof(IsUpdateAvailable));
            OnPropertyChanged(nameof(CanUpdate));
            _ = UpdateDiskSpaceInfoAsync();

            if (error is not null)
                Parent.ShowToast(string.Format(Loc["Toast_UpdateCheckFailed"], error), ToastKind.Error);
            else if (!IsUpdateAvailable)
                Parent.ShowToast(Loc["Toast_UpToDate"], ToastKind.Success);
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private async Task UpdateDiskSpaceInfoAsync()
    {
        try
        {
            var botPath = BotPath;
            var info = await Task.Run(() =>
            {
                var asset = UpdateChecker.Instance.FindAssetForThisPlatform();
                if (asset is null || asset.Size <= 0)
                    return null;

                var availableBytes = DiskSpace.GetAvailableBytes(string.IsNullOrWhiteSpace(botPath) ? "." : botPath);
                if (availableBytes is null)
                    return null;

                return new { Required = DiskSpace.RequiredForInstall(asset.Size), Available = availableBytes.Value };
            });

            DiskSpaceInfo = info is null
                ? null
                : string.Format(Loc["BotView_DiskSpace"], DiskSpace.Format(info.Required), DiskSpace.Format(info.Available));
        }
        catch
        {
            DiskSpaceInfo = null;
        }
    }

    private async Task DownloadAndInstallBotAsync()
    {
        if (_isDownloading)
            return;

        if (UpdateChecker.Instance.IsDownloading)
        {
            Parent.ShowToast(Loc["Error_DownloadInProgress"], ToastKind.Info);
            return;
        }

        Log.Information("Starting download for {BotName} at {BotPath}", Bot.Name, BotPath);
        _isDownloading = true;
        ProgressValue = 0;
        ProgressPercent = "0%";
        ProgressTitle = Loc["Progress_Downloading"];
        ProgressDetail = Loc["Progress_PleaseWait"];
        DownloadSpeed = string.Empty;
        DownloadEta = string.Empty;
        DownloadBytes = string.Empty;
        IsProgressVisible = true;

        // A running bot keeps running during the download and stops only for the file swap.
        var stoppedForUpdate = false;
        var installStarted = false;
        async Task StopBeforeInstall()
        {
            installStarted = true;
            IsInstalling = true;
            if (_process is null)
            {
                // The resume of the last session cannot start this bot during the install, so the update does it.
                stoppedForUpdate = IsResumePending;
                return;
            }
            stoppedForUpdate = true;
            await Dispatcher.UIThread.InvokeAsync(StopForUpdateAsync);
        }

        DownloadResult result;
        try
        {
            result = await UpdateChecker.Instance.DownloadAndInstallBotAsync(Bot.Name, BotPath, OnDownloadProgress, StopBeforeInstall);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Download failed for {BotName}", Bot.Name);
            result = DownloadResult.Failed(ex.Message);
        }

        _isDownloading = false;
        IsInstalling = false;
        IsProgressVisible = false;

        // A failed install can also change the folder: it can bring back a previous install, or fail to do so.
        if (installStarted)
            await ReloadVersionFromPathAsync();

        if (result.Success)
        {
            Log.Information("Download completed for {BotName}", Bot.Name);
            Parent.ShowToast(string.Format(Loc["Toast_BotInstalled"], Name, Version), ToastKind.Success);
        }
        else if (result.Cancelled)
        {
            Log.Information("Download cancelled for {BotName}", Bot.Name);
            Parent.ShowToast(Loc["Toast_DownloadCancelled"], ToastKind.Info);
        }
        else
        {
            Log.Error("Download failed for {BotName}: {Error}", Bot.Name, result.Error);
            Parent.ShowToast(string.Format(Loc["Toast_DownloadFailed"], result.Error), ToastKind.Error);
        }

        UpdateCurrentActivity();
        _ = UpdateDiskSpaceInfoAsync();

        // The user can delete the bot from the list after the install.
        if (stoppedForUpdate && !_disposed)
        {
            // The new version, or the old one when the swap failed.
            if (IsReady)
                StartBot();

            if (!IsRunning)
            {
                _bot.WasRunning = false;
                Parent.UpdateBot(_bot);
            }
        }
    }

    /// <summary>
    /// Stops the bot so that the update can replace its folder. WasRunning stays set, so the bot also starts
    /// again if upeko is closed during the update.
    /// </summary>
    private async Task StopForUpdateAsync()
    {
        var process = _process;
        if (process is null)
            return;

        Log.Information("Stopping bot {BotName} to update it", Bot.Name);
        ProgressTitle = Loc["Progress_StoppingBot"];
        KillProcess();
        UpdateCurrentActivity();

        try
        {
            // Windows keeps the files of a running program locked, and the update moves the whole folder.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await process.WaitForExitAsync(cts.Token);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Bot {BotName} did not exit before the update", Bot.Name);
        }
    }

    private void OnDownloadProgress(DownloadProgressInfo info)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isDownloading) return;
            ProgressValue = info.Progress * 100;
            ProgressPercent = $"{(int)(info.Progress * 100)}%";
            ProgressTitle = info.Status;
            DownloadSpeed = info.BytesDownloaded > 0 ? FormatSpeed(info.SpeedBytesPerSec) : string.Empty;
            DownloadBytes = info.BytesDownloaded > 0 ? FormatProgressBytes(info.BytesDownloaded, info.TotalBytes) : string.Empty;
            DownloadEta = info.BytesDownloaded > 0 ? FormatEta(info.EtaSeconds) : string.Empty;
        });
    }

    private string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec <= 0) return Loc["Progress_Stalled"];
        return bytesPerSec >= 1_048_576
            ? $"{bytesPerSec / 1_048_576:F1} MB/s"
            : $"{bytesPerSec / 1_024:F0} KB/s";
    }

    private static string FormatProgressBytes(long downloaded, long? total)
    {
        var dl = downloaded / 1_048_576.0;
        if (!total.HasValue) return $"{dl:F1} MB";
        var tot = total.Value / 1_048_576.0;
        return $"{dl:F1} / {tot:F1} MB";
    }

    private string FormatEta(double? etaSeconds)
    {
        if (!etaSeconds.HasValue) return Loc["Progress_Calculating"];
        var s = (int)etaSeconds.Value;
        if (s < 0) return Loc["Progress_Calculating"];
        if (s < 60) return $"{s}s";
        if (s < 3600) return $"{s / 60}m {s % 60}s";
        return $"{s / 3600}h {s % 3600 / 60}m";
    }
}
