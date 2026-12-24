using System.Diagnostics;
using upeko.Services;
using Xunit;

namespace upeko.Tests;

public sealed class ToolUpdateTests
{
    [Theory]
    [InlineData("ffmpeg version 6.1.1-essentials_build-www.gyan.dev Copyright (c) 2000-2023 the FFmpeg developers", "6.1.1")]
    [InlineData("ffmpeg version 6.0.1-static https://johnvansickle.com/ffmpeg/  Copyright (c) 2000-2023 the FFmpeg developers", "6.0.1")]
    [InlineData("ffmpeg version n9.1-7-gb19b76de55-20261130 Copyright (c) 2000-2026 the FFmpeg developers\nbuilt with gcc 16.2.0", "9.1")]
    [InlineData("deno 2.9.10 (stable, release, x86_64-unknown-linux-gnu)\nv8 15.8.62.23-rusty\ntypescript 6.0.3", "2.9.10")]
    [InlineData("v24.18.0", "24.18.0")]
    [InlineData("2026.12.08\r\n", "2026.12.08")]
    // Nightly builds have a commit number or a date, not a version.
    [InlineData("ffmpeg version N-121938-g0123456789-20261220 Copyright (c) 2000-2026 the FFmpeg developers\nbuilt with gcc 16.2.0", null)]
    [InlineData("ffmpeg version 2026-12-20-git-0123456789-full_build-www.gyan.dev Copyright (c) 2000-2026 the FFmpeg developers", null)]
    [InlineData("", null)]
    public void Reads_the_version(string output, string? expected)
        => Assert.Equal(expected, ToolVersion.Read(output));

    [Theory]
    [InlineData("6.1.1", "9.1", false, true)]
    [InlineData("9.0.5", "9.1", false, true)]
    [InlineData("9.1", "9.1", false, false)]
    [InlineData("9.1.2", "9.1", false, false)]
    [InlineData("10.0", "9.1", false, false)]
    [InlineData("2.8.3", "2.9.10", true, true)]
    [InlineData("2.9.1", "2.9.10", true, false)]
    [InlineData("2.10.0", "2.9.10", true, false)]
    // The version of a nightly build is unknown, and so is the newest one without internet.
    [InlineData("N-121938", "9.1", false, false)]
    [InlineData("6.1.1", null, false, false)]
    public void Offers_an_update_only_for_an_older_version(string installed, string? newest, bool ignorePatch, bool offered)
    {
        var status = DepStatus.Found("tool", "tool " + installed, newest, ignorePatch);

        Assert.Equal(offered ? DepState.UpdateAvailable : DepState.Installed, status.State);
        Assert.Equal(offered ? newest : null, status.NewVersion);
    }

    [Theory]
    [InlineData(null, @"C:\new")]
    [InlineData(@"C:\old;C:\other", @"C:\new;C:\old;C:\other")]
    [InlineData(@"C:\old;c:\NEW\;C:\other", @"C:\new;C:\old;C:\other")]
    [InlineData(@"C:\new\;C:\old", @"C:\new\;C:\old")]
    public void Puts_the_new_folder_first_in_the_path(string? path, string expected)
        => Assert.Equal(expected, PlatformSpecific.PutFirst(path, @"C:\new"));

    [Fact]
    public void Replaces_a_program_that_runs()
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "macOS does not run a copy of a system program.");

        var folder = Directory.CreateTempSubdirectory("upeko-test-").FullName;
        var program = Path.Combine(folder, "tool.exe");
        var newFile = Path.Combine(folder, "new");
        File.Copy(OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("ComSpec")! : "/bin/sh", program);
        File.WriteAllText(newFile, "new");

        // A shell waits for commands until its input closes.
        using var process = Process.Start(new ProcessStartInfo(program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        try
        {
            PlatformSpecific.ReplaceProgram(newFile, program);

            Assert.False(process.HasExited);
            Assert.Equal("new", File.ReadAllText(program));
        }
        finally
        {
            process.Kill();
            process.WaitForExit();
            // Windows can keep the file of a stopped program locked for a moment.
            try { Directory.Delete(folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
