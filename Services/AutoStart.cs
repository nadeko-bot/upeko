using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using Microsoft.Win32;
using Serilog;

namespace upeko.Services;

/// <summary>
/// Starts Upeko when the user logs in. The entry in the system is the only record of this setting, because
/// the user can also change it there.
/// </summary>
public sealed class AutoStart
{
    /// <summary>
    /// Starts Upeko in the tray, without its window.
    /// </summary>
    public const string BackgroundArgument = "--background";

    private const string EntryName = "Upeko";
    private const string MacLabel = "bot.nadeko.upeko";

    private readonly string _program;
    private readonly string _entryFile;
    private readonly string _runKey;
    private readonly string _approvedKey;

    public static AutoStart Instance { get; } = new(
        Environment.ProcessPath ?? string.Empty,
        OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents")
            // Without DoNotVerify, the path is empty when the user has no ~/.config folder yet.
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolderOption.DoNotVerify), "autostart"),
        @"Software\Microsoft\Windows\CurrentVersion");

    /// <param name="program">The Upeko program that the entry starts.</param>
    /// <param name="entryFolder">The folder of the entry on Linux and macOS.</param>
    /// <param name="registryKey">The key of the current user that holds the entry on Windows.</param>
    public AutoStart(string program, string entryFolder, string registryKey)
    {
        _program = program;
        _entryFile = Path.Combine(entryFolder, OperatingSystem.IsMacOS() ? MacLabel + ".plist" : "upeko.desktop");
        _runKey = registryKey + @"\Run";
        _approvedKey = registryKey + @"\Explorer\StartupApproved\Run";
    }

    /// <summary>
    /// macOS runs a downloaded app from a temporary read-only folder until the user moves it, so an entry
    /// would point to a folder that is gone after a restart.
    /// </summary>
    public bool MustMoveAppFirst => _program.Contains("/AppTranslocation/", StringComparison.Ordinal);

    /// <summary>
    /// The command that starts Upeko in the tray, for a desktop that ignores the entry. Null when the entry is enough.
    /// </summary>
    public string? ManualCommand
        => OperatingSystem.IsLinux() && _program.Length > 0
           && !LinuxDesktop.StartsAutostartEntries(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"))
            ? $"'{_program.Replace("'", "'\\''")}' {BackgroundArgument}"
            : null;

    public bool IsEnabled
    {
        get
        {
            try
            {
                return ReadEntry() is not null;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not read the autostart entry");
                return false;
            }
        }
    }

    public void Enable()
    {
        if (_program.Length == 0)
            throw new InvalidOperationException("The system did not give the path of Upeko.");

        WriteEntry();

        // Task Manager keeps "disabled" here, next to the entry.
        if (OperatingSystem.IsWindows())
        {
            using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey, writable: true);
            approved?.DeleteValue(EntryName, throwOnMissingValue: false);
        }
    }

    public void Disable()
    {
        if (OperatingSystem.IsWindows())
        {
            using var run = Registry.CurrentUser.OpenSubKey(_runKey, writable: true);
            run?.DeleteValue(EntryName, throwOnMissingValue: false);
        }
        else if (File.Exists(_entryFile))
        {
            File.Delete(_entryFile);
        }
    }

    /// <summary>
    /// Points an existing entry to this Upeko. The user updates Upeko with a new file, which can have another
    /// name or folder.
    /// </summary>
    public void CorrectPath()
    {
        try
        {
            if (_program.Length == 0 || MustMoveAppFirst || ReadEntry() is not { } entry || entry == EntryContent())
                return;

            WriteEntry();
            Log.Information("The autostart entry now starts {Program}", _program);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not correct the autostart entry");
        }
    }

    /// <returns>Null when there is no entry, or when the user disabled it in the system.</returns>
    private string? ReadEntry()
    {
        if (OperatingSystem.IsWindows())
        {
            using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey);
            // The first byte is odd when the user disabled the entry.
            if (approved?.GetValue(EntryName) is byte[] { Length: > 0 } state && (state[0] & 1) == 1)
                return null;

            using var run = Registry.CurrentUser.OpenSubKey(_runKey);
            return run?.GetValue(EntryName) as string;
        }

        if (!File.Exists(_entryFile))
            return null;

        var text = File.ReadAllText(_entryFile);
        var isDisabled = OperatingSystem.IsLinux() && text.Split('\n').Select(line => line.Replace(" ", "").Trim())
            .Any(line => line is "Hidden=true" or "X-GNOME-Autostart-enabled=false");
        return isDisabled ? null : text;
    }

    private void WriteEntry()
    {
        if (OperatingSystem.IsWindows())
        {
            using var run = Registry.CurrentUser.CreateSubKey(_runKey);
            run.SetValue(EntryName, EntryContent());
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_entryFile)!);
        File.WriteAllText(_entryFile, EntryContent());
    }

    private string EntryContent()
        => OperatingSystem.IsWindows() ? $"\"{_program}\" {BackgroundArgument}"
            : OperatingSystem.IsMacOS() ? LaunchAgent(_program)
            : DesktopEntry(_program);

    public static string DesktopEntry(string program)
    {
        // A quoted argument escapes these characters. The value itself is a string, which escapes each backslash again.
        var quoted = new StringBuilder();
        foreach (var c in program)
        {
            if (c is '"' or '`' or '$' or '\\')
                quoted.Append('\\');
            quoted.Append(c);
        }

        var exec = quoted.ToString().Replace("\\", "\\\\").Replace("%", "%%");
        return $"""
            [Desktop Entry]
            Type=Application
            Name=Upeko
            Exec="{exec}" {BackgroundArgument}
            Terminal=false

            """.ReplaceLineEndings("\n");
    }

    public static string LaunchAgent(string program)
        => $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key>
                <string>{MacLabel}</string>
                <key>ProgramArguments</key>
                <array>
                    <string>{SecurityElement.Escape(program)}</string>
                    <string>{BackgroundArgument}</string>
                </array>
                <key>RunAtLoad</key>
                <true/>
                <key>ProcessType</key>
                <string>Interactive</string>
            </dict>
            </plist>

            """.ReplaceLineEndings("\n");
}
