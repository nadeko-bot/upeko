namespace upeko.Tests;

/// <summary>
/// A temporary folder with a bot, as upeko sees it: bot, .old-mybot and an extracted release next to each other.
/// </summary>
public sealed class BotFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("upeko-test-").FullName;
    public string Bot => Path.Combine(Root, "bot");
    public string Backup => Path.Combine(Root, ".old-mybot");
    public string Swap => Path.Combine(Root, ".updating-bot");

    public void Install(string version)
        => Services.UpdateChecker.InstallExtractedRelease(MakeRelease(version), Bot, "mybot");

    private string MakeRelease(string version)
    {
        var release = Path.Combine(Root, "release");
        if (Directory.Exists(release))
            Directory.Delete(release, true);

        Write(version, release, "NadekoBot");
        Write("default", release, "data", "NadekoBot.db");
        Write(version, release, "data", "lib", "lib.dll");
        return release;
    }

    public static void MakeBot(string folder, string version, string user)
    {
        Write(version, folder, "NadekoBot");
        Write(user, folder, "data", "creds.yml");
        Write(user, folder, "data", "NadekoBot.db");
        Write(user, folder, "data", "medusae", "m.dll");
        Write(version, folder, "data", "lib", "lib.dll");
    }

    public static void MakeLegacyBot(string folder, string user)
    {
        Write("old", folder, "system", "NadekoBot.exe");
        Write(user, folder, "system", "creds.yml");
        Write(user, folder, "system", "data", "NadekoBot.db");
        Write("shortcut", folder, "NadekoBot.lnk");
    }

    public static void Write(string text, params string[] path)
    {
        var file = Path.Combine(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    public static string? Read(params string[] path)
    {
        var file = Path.Combine(path);
        return File.Exists(file) ? File.ReadAllText(file) : null;
    }

    /// <summary>
    /// Blocks a file the way a running bot does on Windows. Other systems do not lock files, so there
    /// the rights of the file and its folder's parent block the copy and the move.
    /// </summary>
    public static IDisposable Lock(string file, string parentOfMovedFolder)
    {
        if (OperatingSystem.IsWindows())
            return new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        File.SetUnixFileMode(file, UnixFileMode.None);
        File.SetUnixFileMode(parentOfMovedFolder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new Unlock(() =>
        {
            if (OperatingSystem.IsWindows())
                return;
            File.SetUnixFileMode(parentOfMovedFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        });
    }

    public void Dispose() => Directory.Delete(Root, true);

    private sealed class Unlock(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
