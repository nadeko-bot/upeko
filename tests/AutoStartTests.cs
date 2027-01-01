using System.Xml.Linq;
using Microsoft.Win32;
using upeko.Services;
using Xunit;

namespace upeko.Tests;

public sealed class AutoStartTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("upeko-test-").FullName;
    private readonly string _registryKey = @"Software\upeko-test-" + Guid.NewGuid();

    public void Dispose()
    {
        Directory.Delete(_folder, true);
        if (OperatingSystem.IsWindows())
            Registry.CurrentUser.DeleteSubKeyTree(_registryKey, throwOnMissingSubKey: false);
    }

    private AutoStart For(string program) => new(program, Path.Combine(_folder, "autostart"), _registryKey);

    private string Entry()
    {
        if (!OperatingSystem.IsWindows())
            return File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(_folder, "autostart"))));

        using var run = Registry.CurrentUser.OpenSubKey(_registryKey + @"\Run");
        return (string)run!.GetValue("Upeko")!;
    }

    [Fact]
    public void Turns_on_and_off_and_follows_a_new_file()
    {
        var old = For("/apps/old upeko");
        old.CorrectPath();
        Assert.False(old.IsEnabled);

        old.Enable();
        Assert.True(old.IsEnabled);
        Assert.Contains("/apps/old upeko", Entry());
        Assert.Contains("--background", Entry());

        For("/apps/new upeko").CorrectPath();
        Assert.Contains("/apps/new upeko", Entry());
        Assert.DoesNotContain("old", Entry());

        old.Disable();
        Assert.False(old.IsEnabled);
        old.Disable();
    }

    [Fact]
    public void Respects_that_the_user_disabled_it_in_the_system()
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "macOS keeps this outside the entry.");

        var autoStart = For("/apps/upeko");
        autoStart.Enable();
        if (OperatingSystem.IsWindows())
        {
            using var approved = Registry.CurrentUser.CreateSubKey(_registryKey + @"\Explorer\StartupApproved\Run");
            approved.SetValue("Upeko", new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 });
        }
        else
        {
            File.AppendAllText(Path.Combine(_folder, "autostart", "upeko.desktop"), "X-GNOME-Autostart-enabled=false\n");
        }

        Assert.False(autoStart.IsEnabled);
        For("/apps/new").CorrectPath();
        Assert.DoesNotContain("new", Entry());

        autoStart.Enable();
        Assert.True(autoStart.IsEnabled);
    }

    // The examples follow "The Exec key" of the Desktop Entry Specification.
    [Theory]
    [InlineData("/home/a b/upeko", "Exec=\"/home/a b/upeko\" --background")]
    [InlineData("/home/$a/100%/upeko", "Exec=\"/home/\\\\$a/100%%/upeko\" --background")]
    [InlineData("/home/a\\b/upeko", "Exec=\"/home/a\\\\\\\\b/upeko\" --background")]
    public void Escapes_the_path_on_Linux(string program, string line)
        => Assert.Contains(line, AutoStart.DesktopEntry(program).Split('\n'));

    [Theory]
    [InlineData("ubuntu:GNOME", true)]
    [InlineData("KDE", true)]
    [InlineData("Hyprland", false)]
    [InlineData("sway", false)]
    [InlineData(null, false)]
    public void Knows_the_desktops_that_start_programs(string? desktop, bool starts)
        => Assert.Equal(starts, LinuxDesktop.StartsAutostartEntries(desktop));

    [Fact]
    public void Escapes_the_path_on_macOS()
    {
        const string program = "/Users/a & b/Upeko.app/Contents/MacOS/upeko";

        var arguments = XDocument.Parse(AutoStart.LaunchAgent(program)).Descendants("array").Single().Elements();

        Assert.Equal([program, "--background"], arguments.Select(e => e.Value));
    }
}
