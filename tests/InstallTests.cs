using upeko.Services;
using Xunit;
using static upeko.Tests.BotFolder;

namespace upeko.Tests;

public sealed class InstallTests : IDisposable
{
    private readonly BotFolder _folder = new();
    private string Bot => _folder.Bot;
    private string Backup => _folder.Backup;
    private string KeptBackup => _folder.Backup + "-kept-1";

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Update_keeps_the_data_and_replaces_its_own_backup()
    {
        MakeBot(Bot, "v1", "alice");

        _folder.Install("v2");
        _folder.Install("v3");

        Assert.Equal("v3", Read(Bot, "NadekoBot"));
        Assert.Equal("alice", Read(Bot, "data", "creds.yml"));
        Assert.Equal("alice", Read(Bot, "data", "NadekoBot.db"));
        Assert.Equal("alice", Read(Bot, "data", "medusae", "m.dll"));
        Assert.Equal("v3", Read(Bot, "data", "lib", "lib.dll"));
        Assert.Equal("v2", Read(Backup, "NadekoBot"));
        Assert.False(Directory.Exists(KeptBackup));
    }

    [Theory]
    [InlineData("data/NadekoBot.db")] // Upeko 1.3.0 and older: no marker, possibly the only complete data.
    [InlineData("system/data/NadekoBot.db")] // The data of a failed import.
    [InlineData("photo.jpg")] // The user selected a folder with other files.
    public void Backup_that_can_be_the_only_copy_is_kept(string file)
    {
        MakeBot(Bot, "v1", "alice");
        Write("only copy", Backup, file);
        if (file != "data/NadekoBot.db")
            Write("", Backup, ".upeko-backup");
        if (file.StartsWith("system/"))
            Write("other", Backup, "data", "NadekoBot.db");

        _folder.Install("v2");
        _folder.Install("v3");

        Assert.Equal("only copy", Read(KeptBackup, file));
        Assert.Equal("v2", Read(Backup, "NadekoBot"));
    }

    [Fact]
    public void Empty_folder_of_a_new_bot_leaves_no_extra_backup()
    {
        Directory.CreateDirectory(Bot);

        _folder.Install("v1");
        _folder.Install("v2");

        Assert.Equal("default", Read(Bot, "data", "NadekoBot.db"));
        Assert.False(Directory.Exists(KeptBackup));
    }

    [Fact]
    public void Failed_copy_leaves_the_bot_as_it_was()
    {
        MakeBot(Bot, "v1", "alice");

        using (Lock(Path.Combine(Bot, "data", "NadekoBot.db"), Bot))
            Assert.ThrowsAny<Exception>(() => _folder.Install("v2"));

        Assert.Equal("v1", Read(Bot, "NadekoBot"));
        Assert.Equal("alice", Read(Bot, "data", "NadekoBot.db"));
        Assert.Equal("v1", Read(Bot, "data", "lib", "lib.dll"));
    }

    [Fact]
    public void Update_brings_back_a_bot_that_a_killed_update_moved_away()
    {
        MakeBot(_folder.Swap, "v1", "alice");

        _folder.Install("v2");

        Assert.Equal("v2", Read(Bot, "NadekoBot"));
        Assert.Equal("alice", Read(Bot, "data", "NadekoBot.db"));
        Assert.False(Directory.Exists(_folder.Swap));
    }

    [Fact]
    public void Backup_of_a_bot_that_ran_from_it_is_kept()
    {
        MakeBot(Bot, "v1", "alice");
        _folder.Install("v2");
        BotInstaller.RemoveBackupMarker(Backup);

        _folder.Install("v3");

        Assert.Equal("v1", Read(KeptBackup, "NadekoBot"));
        Assert.Equal(Backup, BotInstaller.GetBackupPath(Bot, "mybot"));
    }
}
