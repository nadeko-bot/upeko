using upeko.Services;
using Xunit;
using static upeko.Tests.BotFolder;

namespace upeko.Tests;

public sealed class LegacyImportTests : IDisposable
{
    private readonly BotFolder _folder = new();
    private string Bot => _folder.Bot;
    private string LegacyDb => Path.Combine(Bot, "system", "data", "NadekoBot.db");

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Import_moves_the_data_and_the_token()
    {
        MakeLegacyBot(Bot, "alice");
        Write("older token", Bot, "system", "data", "creds.yml");

        LegacyImport.Import(Bot);

        Assert.Equal("alice", Read(Bot, "data", "NadekoBot.db"));
        Assert.Equal("alice", Read(Bot, "data", "creds.yml"));
        Assert.Equal("older token", Read(Bot, "data", "creds.yml.bak"));
        Assert.False(Directory.Exists(Path.Combine(Bot, "system")));
        Assert.Null(Read(Bot, "NadekoBot.lnk"));
    }

    [Fact]
    public void Install_keeps_a_data_folder_that_the_import_replaces()
    {
        MakeLegacyBot(Bot, "alice");
        Write("bob", Bot, "data", "NadekoBot.db");

        _folder.Install("v1");
        _folder.Install("v2");

        Assert.Equal("alice", Read(Bot, "data", "NadekoBot.db"));
        Assert.Equal("bob", Read(_folder.Backup + "-kept-1", "data-kept-1", "NadekoBot.db"));
    }

    [Fact]
    public void Install_does_not_replace_the_data_of_an_installed_bot()
    {
        MakeLegacyBot(Bot, "old");
        MakeBot(Bot, "v1", "alice");
        Write("v1", Bot, PlatformSpecific.GetExecutableName());

        _folder.Install("v2");

        Assert.Equal("alice", Read(Bot, "data", "NadekoBot.db"));
        Assert.Equal("old", Read(_folder.Backup, "system", "data", "NadekoBot.db"));
    }

    [Fact]
    public void Failed_import_changes_no_data_and_works_on_the_next_try()
    {
        MakeLegacyBot(Bot, "alice");
        Write("bob", Bot, "data", "NadekoBot.db");

        using (Lock(LegacyDb, Path.Combine(Bot, "system")))
            Assert.ThrowsAny<Exception>(() => LegacyImport.Import(Bot));

        Assert.Equal("alice", Read(LegacyDb));
        Assert.Equal("alice", Read(Bot, "system", "creds.yml"));
        Assert.Equal("bob", Read(Bot, "data", "NadekoBot.db"));
        Assert.False(Directory.Exists(Path.Combine(Bot, "data-kept-1")));

        LegacyImport.Import(Bot);
        Assert.Equal("alice", Read(Bot, "data", "NadekoBot.db"));
        Assert.Equal("alice", Read(Bot, "data", "creds.yml"));
    }

    [Fact]
    public void Install_imports_the_data_that_the_first_start_could_not_import()
    {
        MakeLegacyBot(Bot, "alice");

        _folder.Install("v1");
        _folder.Install("v2");

        Assert.Equal("v2", Read(Bot, "NadekoBot"));
        Assert.Equal("alice", Read(Bot, "data", "NadekoBot.db"));
        Assert.Equal("alice", Read(Bot, "data", "creds.yml"));
    }

    [Fact]
    public void Install_stops_while_the_old_bot_uses_the_data()
    {
        MakeLegacyBot(Bot, "alice");

        using (Lock(LegacyDb, Path.Combine(Bot, "system")))
            Assert.Throws<InstallException>(() => _folder.Install("v1"));

        Assert.Null(Read(Bot, "NadekoBot"));
        Assert.Equal("alice", Read(LegacyDb));
        Assert.False(Directory.Exists(_folder.Backup));
    }
}
