using System.Diagnostics;
using upeko.Models;
using upeko.Services;
using Xunit;

namespace upeko.Tests;

public sealed class LeftoverBotTests : IDisposable
{
    private readonly Process _process = Start();
    private readonly BotModel _bot = new();

    public LeftoverBotTests() => LeftoverBot.Remember(_bot, _process);

    public void Dispose()
    {
        if (!_process.HasExited)
            _process.Kill();
        _process.Dispose();
    }

    [Fact]
    public void Bot_of_the_last_session_is_stopped()
    {
        var name = _process.ProcessName;

        Assert.True(LeftoverBot.Stop(_bot, name));

        Assert.True(_process.WaitForExit(5000));
        Assert.False(LeftoverBot.Stop(_bot, name));
    }

    [Fact]
    public void Other_program_with_the_same_id_keeps_running()
    {
        Assert.False(LeftoverBot.Stop(_bot));

        _bot.ProcessStartedAt -= TimeSpan.FromMinutes(1);
        Assert.False(LeftoverBot.Stop(_bot, _process.ProcessName));

        Assert.False(_process.HasExited);
    }

    private static Process Start()
        => OperatingSystem.IsWindows()
            ? Process.Start(new ProcessStartInfo("ping", "-n 60 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!
            : Process.Start("sleep", "60");
}
