using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace upeko;

public static class PlatformSpecific
{
    private static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public static string GetExecutableName()
        => IsWindows ? "NadekoBot.exe" : "NadekoBot";

    /// <summary>
    /// Gets the OS identifier for the download URL.
    /// </summary>
    public static string GetOS()
    {
        if (IsWindows)
            return "win";

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return "osx";

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return "linux";

        throw new PlatformNotSupportedException("Unsupported OS platform");
    }

    /// <summary>
    /// Gets the architecture identifier for the download URL.
    /// </summary>
    public static string GetArchitecture()
        => RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => throw new PlatformNotSupportedException(
                $"Unsupported architecture: {RuntimeInformation.ProcessArchitecture}")
        };

    /// <summary>
    /// Opens a folder, file or URL with the system's default handler
    /// (Explorer, Finder or xdg-open).
    /// </summary>
    public static void Open(string target)
    {
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>
    /// Where upeko installs ffmpeg, yt-dlp and deno on Linux and macOS.
    /// </summary>
    public static string UnixToolsDirectory
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");

    /// <summary>
    /// Where upeko installs ffmpeg, yt-dlp and deno on Windows, each in its own folder. Only upeko uses it,
    /// so an install can replace what is there. A folder such as C:\ffmpeg can belong to the user.
    /// </summary>
    public static string WindowsToolsDirectory
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "upeko", "tools");

    /// <summary>
    /// The PATH upeko uses to look for tools and to start bots. On Linux and macOS it puts
    /// ~/.local/bin (and ~/.local/sbin, where older upeko versions installed tools) first,
    /// because desktop sessions often start apps without them on PATH.
    /// </summary>
    public static string GetToolSearchPath()
    {
        var current = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        if (IsWindows)
            return current;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var extra = new[] { UnixToolsDirectory, Path.Combine(home, ".local", "sbin") };
        var parts = current.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(Path.PathSeparator, extra.Concat(parts).Distinct());
    }

    /// <summary>
    /// Creates a ProcessStartInfo for a tool. It needs the full path: with a name only, Windows also starts
    /// a program that is next to upeko.exe, for example in the Downloads folder.
    /// </summary>
    public static ProcessStartInfo ToolStartInfo(string path, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        psi.Environment["PATH"] = GetToolSearchPath();
        return psi;
    }

    /// <summary>
    /// The full path of the copy of a tool that upeko and its bots use, or null when there is none.
    /// </summary>
    public static string? FindTool(string name)
    {
        var fileName = IsWindows ? name + ".exe" : name;
        return GetToolSearchPath()
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir.Trim('"'), fileName))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// True if the copy of the tool in use is in a folder where this or an older upeko installs tools.
    /// Upeko offers no update for the others: the user or a package manager takes care of them.
    /// </summary>
    public static bool IsInstalledByUpeko(string name)
    {
        if (FindTool(name) is not { } path)
            return false;

        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!IsWindows)
        {
            // A link belongs to another installer.
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return new FileInfo(path).LinkTarget is null
                   && (folder == UnixToolsDirectory || folder == Path.Combine(home, ".local", "sbin"));
        }

        // A new process gets the system PATH before the user PATH, so a new version could not replace a copy there.
        var systemPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? string.Empty;
        if (systemPath.Split(';', StringSplitOptions.RemoveEmptyEntries).Any(f => IsSameFolder(f, folder)))
            return false;

        // Upeko 1.4.0 and older used only these two folders. Others in C:\ffmpeg belong to the user.
        var root = Path.GetPathRoot(Environment.SystemDirectory)!;
        return folder.StartsWith(WindowsToolsDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               || IsSameFolder(folder, Path.Combine(root, "ffmpeg", "ffmpeg-6.1.1-essentials_build", "bin"))
               || IsSameFolder(folder, Path.Combine(root, "deno"));
    }

    /// <summary>
    /// Replaces a program, also while a bot runs it.
    /// </summary>
    public static void ReplaceProgram(string newFile, string target)
    {
        if (!IsWindows || !File.Exists(target))
        {
            File.Move(newFile, target, overwrite: true);
            return;
        }

        // Windows can rename a program that runs, but not overwrite it.
        var old = $"{target}.{Guid.NewGuid()}.old";
        File.Move(target, old);
        try
        {
            File.Move(newFile, target);
        }
        catch
        {
            File.Move(old, target);
            throw;
        }

        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(target)!, Path.GetFileName(target) + ".*.old"))
        {
            // A program that still runs stays until the next update.
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Puts a folder first in the user's PATH (Windows only) and in this process's PATH, so bots started from
    /// this session find the tool without restarting upeko. First, because an older copy of the tool can be there.
    /// </summary>
    public static void AddToUserPath(string folder)
    {
        if (!IsWindows)
            return;

        foreach (var target in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Process })
        {
            var path = Environment.GetEnvironmentVariable("PATH", target);
            var newPath = PutFirst(path, folder);
            if (newPath != path)
                Environment.SetEnvironmentVariable("PATH", newPath, target);
        }
    }

    /// <summary>
    /// A Windows PATH with the folder at the start, and all other folders in the same order.
    /// </summary>
    public static string PutFirst(string? path, string folder)
    {
        var folders = (path ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);
        return folders.Length > 0 && IsSameFolder(folders[0], folder)
            ? path!
            : string.Join(';', folders.Where(f => !IsSameFolder(f, folder)).Prepend(folder));
    }

    private static bool IsSameFolder(string a, string b)
        => string.Equals(a.Trim('"').TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    public static void MakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return;

        File.SetUnixFileMode(path, File.GetUnixFileMode(path)
                                   | UnixFileMode.UserExecute
                                   | UnixFileMode.GroupExecute
                                   | UnixFileMode.OtherExecute);
    }
}
