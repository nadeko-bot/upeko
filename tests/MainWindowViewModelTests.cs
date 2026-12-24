using System.Net;
using upeko.Models;
using upeko.Services;
using upeko.ViewModels;
using Xunit;

namespace upeko.Tests;

public sealed class MainWindowViewModelTests
{
    private readonly MemoryRepository _repository = new();

    // The view model checks GitHub for releases. A closed local port keeps the tests off the network.
    static MainWindowViewModelTests() => HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9");

    [Fact]
    public void Delete_removes_the_bot_of_the_dialog_and_not_the_bot_on_the_page()
    {
        var main = new MainWindowViewModel(_repository);
        var list = (BotListViewModel)main.CurrentView;
        var (alice, bob) = (list.Bots[0], list.Bots[1]);

        main.NavigateToDetail(alice);
        alice.ShowDeleteModalCommand.Execute(null);
        main.NavigateToDetail(bob);
        main.ConfirmDeleteCommand.Execute(null);

        Assert.Equal([bob], list.Bots);
        Assert.Equal(["bob"], _repository.GetBots().Select(b => b.Name));
        Assert.Same(bob, main.CurrentView);
    }

    [Fact]
    public void Message_waits_until_the_error_is_closed()
    {
        var main = new MainWindowViewModel(_repository);

        main.ShowToast("error", ToastKind.Error);
        main.ShowToast("info");
        Assert.Equal("error", main.ToastMessage);

        main.DismissToastCommand.Execute(null);
        Assert.Equal(("info", ToastKind.Info, true), (main.ToastMessage, main.ToastKind, main.IsToastVisible));

        main.DismissToastCommand.Execute(null);
        Assert.False(main.IsToastVisible);
    }

    /// <summary>
    /// Two bots that are not installed, so that the view model starts no program and changes no settings file.
    /// </summary>
    private sealed class MemoryRepository : IBotRepository
    {
        private readonly ConfigModel _config = new()
        {
            Bots = [new BotModel { Name = "alice" }, new BotModel { Name = "bob" }],
        };

        public bool RecoveredFromBackup => false;
        public bool LegacyListFailed => false;
        public IReadOnlyList<string> FailedImports => [];
        public ConfigModel GetConfig() => _config;
        public List<BotModel> GetBots() => _config.Bots;
        public void AddBot(BotModel bot) => _config.Bots.Add(bot);
        public void UpdateBot(BotModel bot) { }
        public void RemoveBot(BotModel bot) => _config.Bots.Remove(bot);
        public void SaveConfig() { }
    }
}
