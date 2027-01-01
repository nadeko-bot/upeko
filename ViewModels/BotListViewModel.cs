using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using upeko.Models;
using upeko.Services;

namespace upeko.ViewModels;

public partial class BotListViewModel : ViewModelBase
{
    private readonly MainWindowViewModel _main;
    private readonly IBotRepository _botRepository;

    public ObservableCollection<BotViewModel> Bots { get; }

    [ObservableProperty]
    private bool _isEmpty;

    public MainWindowViewModel Main => _main;

    public ReleaseNewsViewModel ReleaseNews { get; }

    public BotListViewModel(MainWindowViewModel main, IBotRepository botRepository)
    {
        _main = main;
        _botRepository = botRepository;

        if (_botRepository.RecoveredFromBackup)
            // An error, so that the message about the resumed bots does not replace it.
            _main.ShowToast(Loc["Toast_RecoveredFromBackup"], ToastKind.Error);
        else if (_botRepository.LegacyListFailed)
            _main.ShowToast(Loc["Toast_LegacyListFailed"], ToastKind.Error);
        else if (_botRepository.FailedImports.Count > 0)
            _main.ShowToast(string.Format(Loc["Toast_ImportFailed"], string.Join(", ", _botRepository.FailedImports)), ToastKind.Error);

        Bots = new ObservableCollection<BotViewModel>();
        LoadBots();

        UpdateEmpty();
        Bots.CollectionChanged += (_, _) => UpdateEmpty();
        ReleaseNews = new ReleaseNewsViewModel(this);

        LocalizationService.Instance.LanguageChanged += () => OnPropertyChanged(nameof(Loc));

        _ = Dispatcher.UIThread.InvokeAsync(ResumeSessionAsync);
    }

    private void LoadBots()
    {
        Bots.Clear();
        foreach (var botModel in _botRepository.GetBots())
        {
            // Before the bot is in the list, so that nothing can start or update it while the old process runs.
            LeftoverBot.Stop(botModel);
            Bots.Add(new BotViewModel(this, botModel));
        }
    }

    private async Task ResumeSessionAsync()
    {
        // IsReady is certain only after each bot has read its version, which can take seconds on a slow disk.
        try
        {
            await Task.WhenAll(Bots.Select(b => b.VersionLoaded));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read the version of every bot before resuming");
        }

        var botsToResume = Bots.Where(b => b.Bot.WasRunning && b.IsReady).ToList();
        if (botsToResume.Count == 0)
            return;

        foreach (var bot in botsToResume)
            bot.IsResumePending = true;

        await WaitForNetworkAsync();

        Log.Information("Resuming {Count} bot(s) from previous session", botsToResume.Count);
        ShowToast(string.Format(Loc["Toast_ResumingBots"], botsToResume.Count));

        foreach (var bot in botsToResume)
        {
            // The user started it, and possibly stopped it again, during the wait.
            if (!bot.IsResumePending)
                continue;

            bot.StartBotCommand.Execute(null);

            if (bot != botsToResume[^1])
                await Task.Delay(3000);
        }
    }

    /// <summary>
    /// NadekoBot exits when it cannot reach Discord at its start, and right after the login the computer is
    /// often not connected yet. After 5 minutes the bots start anyway, because a proxy can also hide the name.
    /// </summary>
    private async Task WaitForNetworkAsync()
    {
        var waited = Stopwatch.StartNew();
        var isFirstTry = true;
        while (waited.Elapsed < TimeSpan.FromMinutes(5))
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await Dns.GetHostAddressesAsync("discord.com", timeout.Token);
                return;
            }
            catch (Exception ex)
            {
                if (isFirstTry)
                {
                    isFirstTry = false;
                    Log.Warning("Waiting for the network before the bots start: {Error}", ex.Message);
                    ShowToast(Loc["Toast_WaitingForNetwork"]);
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }

    private void UpdateEmpty()
    {
        IsEmpty = Bots.Count == 0;
    }

    [RelayCommand]
    private void SelectBot(BotViewModel bot)
    {
        _main.NavigateToDetail(bot);
    }

    public void ShowDetail(BotViewModel bot) => _main.NavigateToDetail(bot);

    [RelayCommand]
    private void AddBot()
    {
        var guid = Guid.NewGuid();
        var botName = $"bot-{guid.ToString()[..5]}";

        var defaultPath = Path.GetFullPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Personal),
            "upeko",
            botName));

        var botModel = new BotModel
        {
            Guid = guid,
            Name = botName,
            PathUri = defaultPath
        };

        _botRepository.AddBot(botModel);
        Bots.Add(new BotViewModel(this, botModel));
        Log.Information("Created bot instance {BotName} at {BotPath}", botModel.Name, defaultPath);
        ShowToast(Loc["Toast_InstanceCreated"], ToastKind.Success);
    }

    [RelayCommand]
    private Task ShowChangelog() => _main.OpenChangelogAsync(null);

    public Task ShowChangelogFor(BotViewModel bot) => _main.OpenChangelogAsync(bot);

    public void UpdateBot(BotModel bot)
    {
        _botRepository.UpdateBot(bot);
    }

    public void RemoveBot(BotViewModel botViewModel)
    {
        Log.Information("Deleted bot instance {BotName}", botViewModel.Bot.Name);
        botViewModel.PrepareForRemoval();
        _botRepository.RemoveBot(botViewModel.Bot);
        Bots.Remove(botViewModel);
    }

    /// <summary>
    /// Stops all running bots because upeko is quitting.
    /// </summary>
    public void StopAllForExit()
    {
        foreach (var bot in Bots)
            bot.StopForExit();
    }

    /// <summary>
    /// Stops all running bots because the system ends the session. They start again with the next Upeko.
    /// </summary>
    public void StopAllForSystemShutdown(DateTime requestedAt)
    {
        StopAllForExit();
        foreach (var bot in Bots)
            bot.KeepRunningAfterSystemShutdown(requestedAt);
    }

    public void RemoveNavigation()
    {
        _main.NavigateToList();
    }

    public void RequestDelete(BotViewModel bot)
    {
        _main.RequestDelete(bot);
    }

    public void ShowToast(string message, ToastKind kind = ToastKind.Info)
        => _main.ShowToast(message, kind);

    public ConfigModel GetConfig() => _botRepository.GetConfig();

    public void SaveConfig() => _botRepository.SaveConfig();
}
