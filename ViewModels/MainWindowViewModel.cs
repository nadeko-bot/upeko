using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Json;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using upeko.Models;
using upeko.Services;

namespace upeko.ViewModels;

public record LanguageOption(string Code, string DisplayName);

public enum ToastKind
{
    Info,
    Success,
    Error,
}

public partial class MainWindowViewModel : ViewModelBase
{
    private const string UpEkoReleaseUrl = "https://github.com/nadeko-bot/upeko/releases/latest";
    private const string DiscordUrl = "https://discord.gg/nadekobot";
    private const string PatreonUrl = "https://patreon.com/join/nadekobot";
    private const string CloudUrl = "https://cloud.nadeko.bot";

    private static readonly System.Net.Http.HttpClient _httpClient = new()
    {
        DefaultRequestHeaders = { { "User-Agent", "Upeko-Update-Checker" } }
    };

    [ObservableProperty]
    private ViewModelBase _currentView;

    [ObservableProperty]
    private bool _isDarkTheme;

    [ObservableProperty]
    private bool _isUpEkoUpdateAvailable;

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    [ObservableProperty]
    private bool _isToastVisible;

    [ObservableProperty]
    private ToastKind _toastKind = ToastKind.Info;

    [ObservableProperty]
    private bool _isDeleteModalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteModalMessage))]
    private BotViewModel? _botToDelete;

    [ObservableProperty]
    private bool _isExitModalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExitModalMessage))]
    private int _runningBotCount;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStartAtLoginError))]
    private string? _startAtLoginError;

    public bool HasStartAtLoginError => StartAtLoginError is not null;

    [ObservableProperty]
    private bool _minimizeToTray = true;

    [ObservableProperty]
    private LanguageOption _selectedLanguageOption;

    public List<LanguageOption> LanguageOptions { get; } = LocalizationService.Languages
        .Select(kv => new LanguageOption(kv.Key, kv.Value))
        .ToList();

    public ChangelogViewModel Changelog { get; }

    public FfmpegDepViewModel Ffmpeg { get; }
    public YtdlDepViewModel Ytdlp { get; }
    public JsDepViewModel Js { get; }

    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);

    private readonly BotListViewModel _botListViewModel;
    private readonly DispatcherTimer _updateTimer;
    private DispatcherTimer? _toastTimer;
    private readonly Queue<(string Message, ToastKind Kind)> _waitingToasts = new();

    public string CurrentVersion { get; }

    public string DeleteModalMessage =>
        $"{Loc["Modal_DeletePrefix"]}{BotToDelete?.Name}{Loc["Modal_DeleteSuffix"]}";

    public string ExitModalMessage =>
        string.Format(Loc["Modal_ExitMessage"], RunningBotCount);

    /// <summary>
    /// Raised when the ViewModel wants the app to quit.
    /// MainWindow subscribes to this in OnDataContextChanged.
    /// </summary>
    public Action? CloseRequested { get; set; }

    public MainWindowViewModel(IBotRepository botRepository)
    {
        Ffmpeg = new FfmpegDepViewModel();
        Ytdlp = new YtdlDepViewModel();
        Js = new JsDepViewModel();
        Changelog = new ChangelogViewModel(this);

        _botListViewModel = new BotListViewModel(this, botRepository);
        _currentView = _botListViewModel;

        var config = _botListViewModel.GetConfig();
        _minimizeToTray = config.MinimizeToTray;
        _selectedLanguageOption = LanguageOptions.FirstOrDefault(l => l.Code == config.Language)
                                  ?? LanguageOptions.First();

        // Show "1.2.3", not the assembly's "1.2.3.0".
        CurrentVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0";

        _isDarkTheme = config.IsDarkTheme;
        if (Application.Current != null)
            Application.Current.RequestedThemeVariant = _isDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;

        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;

        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            await Task.Delay(1000);
            await Task.WhenAll(
                CheckDepsAsync(),
                CheckForUpEkoUpdatesAsync());
        });

        // Upeko often runs in the tray for days; check again for releases that come out in that time.
        _updateTimer = new DispatcherTimer { Interval = UpdateCheckInterval };
        _updateTimer.Tick += async (_, _) => await RunUpdateChecksAsync();
        _updateTimer.Start();
    }

    /// <summary>
    /// Checks for new NadekoBot and Upeko releases. Tells the user when a new NadekoBot release can update a bot.
    /// </summary>
    public async Task RunUpdateChecksAsync()
    {
        var before = UpdateChecker.Instance.LatestRelease?.TagName;
        var error = await UpdateChecker.Instance.CheckForUpdatesAsync();
        var latest = UpdateChecker.Instance.LatestRelease?.TagName;

        if (error is null && latest is not null && latest != before
            && _botListViewModel.Bots.Any(b => b.IsUpdateAvailable))
        {
            var message = string.Format(Loc["Notify_BotUpdate"], UpdateChecker.Instance.LatestVersion);
            ShowToast(message);
            if (Application.Current is App app)
                app.SendSystemNotification(Loc["Tray_Tooltip"], message);
        }

        await CheckForUpEkoUpdatesAsync();
    }

    private Task CheckDepsAsync()
        => Task.WhenAll(Ffmpeg.CheckAsync(), Ytdlp.CheckAsync(), Js.CheckAsync());

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(Loc));
        OnPropertyChanged(nameof(DeleteModalMessage));
        OnPropertyChanged(nameof(ExitModalMessage));
    }

    partial void OnMinimizeToTrayChanged(bool value)
    {
        var config = _botListViewModel.GetConfig();
        config.MinimizeToTray = value;
        _botListViewModel.SaveConfig();
    }

    partial void OnIsDarkThemeChanged(bool value)
    {
        if (Application.Current != null)
            Application.Current.RequestedThemeVariant = value ? ThemeVariant.Dark : ThemeVariant.Light;

        var config = _botListViewModel.GetConfig();
        config.IsDarkTheme = value;
        _botListViewModel.SaveConfig();
    }

    partial void OnSelectedLanguageOptionChanged(LanguageOption value)
    {
        if (value is null) return;
        LocalizationService.Instance.SetLanguage(value.Code);
        var config = _botListViewModel.GetConfig();
        config.Language = value.Code;
        _botListViewModel.SaveConfig();
    }

    [RelayCommand]
    private void OpenSettings()
    {
        StartAtLoginError = null;
        // The user can also change it in the system.
        ReadStartAtLogin();
        IsSettingsOpen = true;
    }

    [RelayCommand]
    private void CloseSettings()
    {
        IsSettingsOpen = false;
    }

    private bool _startAtLogin;

    public bool StartAtLogin
    {
        get => _startAtLogin;
        set
        {
            if (!SetProperty(ref _startAtLogin, value))
                return;

            ApplyStartAtLogin(value);
            OnPropertyChanged(nameof(ShowManualStart));
        }
    }

    /// <summary>
    /// Shown while the setting is on, on a desktop that possibly ignores the autostart entry.
    /// </summary>
    public string? ManualStartCommand => AutoStart.Instance.ManualCommand;

    public bool ShowManualStart => StartAtLogin && ManualStartCommand is not null;

    private void ReadStartAtLogin()
    {
        SetProperty(ref _startAtLogin, AutoStart.Instance.IsEnabled, nameof(StartAtLogin));
        OnPropertyChanged(nameof(ShowManualStart));
    }

    private void ApplyStartAtLogin(bool enable)
    {
        StartAtLoginError = null;
        try
        {
            if (enable && AutoStart.Instance.MustMoveAppFirst)
                StartAtLoginError = Loc["Settings_MoveAppFirst"];
            else if (enable)
                AutoStart.Instance.Enable();
            else
                AutoStart.Instance.Disable();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not change the autostart entry");
            StartAtLoginError = string.Format(Loc["Settings_StartAtLoginFailed"], ex.Message);
        }

        // Later, because the switch ignores a change that comes while it sets the value.
        if (HasStartAtLoginError)
            Dispatcher.UIThread.Post(ReadStartAtLogin);
        else
            Log.Information("Start at login: {Enabled}", enable);
    }

    [RelayCommand]
    private void OpenDiscord() => OpenUrl(DiscordUrl);

    [RelayCommand]
    private void OpenUpEkoRelease() => OpenUrl(UpEkoReleaseUrl);

    [RelayCommand]
    private void OpenPatreon() => OpenUrl(PatreonUrl);

    /// <param name="content">Where in upeko the link was clicked; NadeKloud records it with the signup.</param>
    [RelayCommand]
    private void OpenCloud(string? content) => OpenUrl(CloudLink(content ?? "app"));

    public static string CloudLink(string content)
        => $"{CloudUrl}/?ref=upeko&utm_source=upeko&utm_medium=app&utm_content={Uri.EscapeDataString(content)}";

    /// <summary>
    /// Shows the NadekoBot changes newer than the bot's version; without a bot, newer than the oldest installed one.
    /// </summary>
    public Task OpenChangelogAsync(BotViewModel? bot)
    {
        var since = bot?.Version ?? _botListViewModel.Bots
            .Select(b => b.Version)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .OrderBy(v => v!, Comparer<string>.Create(VersionUtil.Compare))
            .FirstOrDefault();

        return Changelog.OpenAsync(since, bot);
    }

    /// <summary>
    /// Records that the user read the notes up to <paramref name="release"/>, which hides its release strip.
    /// </summary>
    public void MarkBotReleaseSeen(string release) => _botListViewModel.ReleaseNews.MarkSeen(release);

    [RelayCommand]
    private void OpenUrl(string url)
    {
        try
        {
            PlatformSpecific.Open(url);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to open {Url}", url);
            ShowToast(string.Format(Loc["Toast_OpenFailed"], ex.Message), ToastKind.Error);
        }
    }

    public void NavigateToList()
    {
        CurrentView = _botListViewModel;
    }

    public void NavigateToDetail(BotViewModel botViewModel)
    {
        botViewModel.RefreshToken();
        CurrentView = botViewModel;
    }

    /// <summary>
    /// Shows a message in place of the one that is visible. While an error is visible, a different message waits.
    /// </summary>
    public void ShowToast(string message, ToastKind kind = ToastKind.Info)
    {
        if (IsToastVisible && ToastKind == ToastKind.Error && message != ToastMessage)
        {
            if (!_waitingToasts.Contains((message, kind)))
                _waitingToasts.Enqueue((message, kind));
            return;
        }

        ToastMessage = message;
        ToastKind = kind;
        IsToastVisible = true;

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer
        {
            // Errors stay longer, they usually need to be read.
            Interval = TimeSpan.FromSeconds(kind == ToastKind.Error ? 8 : 3)
        };
        _toastTimer.Tick += (_, _) => DismissToast();
        _toastTimer.Start();
    }

    [RelayCommand]
    private void DismissToast()
    {
        _toastTimer?.Stop();
        IsToastVisible = false;

        if (_waitingToasts.TryDequeue(out var next))
            ShowToast(next.Message, next.Kind);
    }

    public void RequestDelete(BotViewModel bot)
    {
        BotToDelete = bot;
        IsDeleteModalOpen = true;
    }

    [RelayCommand]
    private void CancelDelete()
    {
        IsDeleteModalOpen = false;
    }

    [RelayCommand]
    private void ConfirmDelete()
    {
        IsDeleteModalOpen = false;
        if (IsInstallRunning())
            return;

        // Not the bot on the page: upeko can open the page of another bot while the dialog is open.
        if (BotToDelete is not { } bot)
            return;

        _botListViewModel.RemoveBot(bot);
        if (CurrentView == bot)
            NavigateToList();
        BotToDelete = null;
        ShowToast(Loc["Toast_InstanceDeleted"], ToastKind.Success);
    }

    /// <summary>
    /// Returns true when upeko can quit right away; otherwise shows the exit confirmation.
    /// </summary>
    public bool RequestExit()
    {
        if (IsInstallRunning())
            return false;

        var running = _botListViewModel.Bots.Count(b => b.IsRunning);
        if (running == 0)
            return true;

        RunningBotCount = running;
        IsExitModalOpen = true;
        return false;
    }

    public bool IsInstallingBot => _botListViewModel.Bots.Any(b => b.IsInstalling);

    /// <summary>
    /// True, with a message to the user, while the files of a bot are replaced.
    /// </summary>
    private bool IsInstallRunning()
    {
        if (!IsInstallingBot)
            return false;

        ShowToast(Loc["Toast_InstallRunning"]);
        return true;
    }

    [RelayCommand]
    private void CancelExit()
    {
        IsExitModalOpen = false;
    }

    [RelayCommand]
    private void ConfirmExit()
    {
        IsExitModalOpen = false;
        // The install possibly started while the dialog was open.
        if (IsInstallRunning())
            return;

        StopBotsForExit();
        CloseRequested?.Invoke();
    }

    public void StopBotsForExit() => _botListViewModel.StopAllForExit();

    public void StopBotsForSystemShutdown(DateTime requestedAt) => _botListViewModel.StopAllForSystemShutdown(requestedAt);

    [RelayCommand]
    private async Task InstallDep(string dep)
    {
        DepViewModel? vm = dep switch
        {
            "ffmpeg" => Ffmpeg,
            "ytdlp" => Ytdlp,
            "js" => Js,
            _ => null
        };

        if (vm is null || (!vm.IsNotInstalled && !vm.IsUpdateAvailable))
            return;

        var isUpdate = vm.IsUpdateAvailable;
        ShowToast(isUpdate
            ? string.Format(Loc["Toast_UpdatingDep"], vm.Status.Program, vm.Status.NewVersion)
            : string.Format(Loc["Toast_InstallingDep"], vm.DisplayName));

        if (await vm.InstallAsync())
        {
            // On Windows, the new version is in another folder, and a running bot keeps its old PATH.
            var needsRestart = isUpdate && OperatingSystem.IsWindows() && _botListViewModel.Bots.Any(b => b.IsRunning);
            ShowToast(string.Format(Loc[needsRestart ? "Toast_DepUpdatedRestart" : "Toast_DepInstalled"], vm.Label),
                ToastKind.Success);
        }
        else
            ShowToast(vm.LastError ?? string.Format(Loc["Toast_DepInstallFailed"], vm.Status.Program ?? vm.DisplayName), ToastKind.Error);
    }

    private async Task CheckForUpEkoUpdatesAsync()
    {
        try
        {
            using var response = await _httpClient.GetAsync("https://api.github.com/repos/nadeko-bot/upeko/releases/latest");
            response.EnsureSuccessStatusCode();

            var newRelease = await response.Content.ReadFromJsonAsync(SourceJsonSerializer.Default.ReleaseModel);

            if (newRelease != null)
            {
                var latestVersion = newRelease.TagName?.TrimStart('v') ?? "1.0.0";
                IsUpEkoUpdateAvailable = VersionUtil.Compare(CurrentVersion, latestVersion) < 0;
                if (IsUpEkoUpdateAvailable)
                    Log.Information("Upeko update available: {Latest} (current: {Current})", latestVersion, CurrentVersion);
                else
                    Log.Information("Upeko is up to date: {Current}", CurrentVersion);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error checking for Upeko updates");
            IsUpEkoUpdateAvailable = false;
        }
    }
}
