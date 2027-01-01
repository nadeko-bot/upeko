using System;
using System.Linq;
using System.Threading.Tasks;
using Serilog;
using Tmds.DBus.Protocol;

namespace upeko.Services;

/// <summary>
/// What the desktop of a Linux user offers. It differs between desktops, for example GNOME has no tray.
/// </summary>
public static class LinuxDesktop
{
    // These start the programs in ~/.config/autostart. Window managers such as Hyprland, Sway and i3 do not.
    private static readonly string[] AutostartDesktops =
    [
        "GNOME", "KDE", "XFCE", "X-Cinnamon", "Cinnamon", "MATE", "LXQt", "LXDE", "Budgie", "Unity", "Pantheon",
        "Deepin", "DDE",
    ];

    /// <summary>
    /// False when the desktop possibly ignores the autostart entry.
    /// </summary>
    /// <param name="currentDesktop">XDG_CURRENT_DESKTOP, for example "ubuntu:GNOME".</param>
    public static bool StartsAutostartEntries(string? currentDesktop)
        => (currentDesktop ?? string.Empty).Split(':')
            .Any(name => AutostartDesktops.Contains(name, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// True when a program shows tray icons, for example the tray module of Waybar. Null when the check failed.
    /// </summary>
    public static async Task<bool?> HasTrayAsync()
    {
        try
        {
            if (DBusAddress.Session is not { } address)
                return false;

            using var connection = new DBusConnection(address);
            var timeout = TimeSpan.FromSeconds(3);
            await connection.ConnectAsync().AsTask().WaitAsync(timeout);
            return (await connection.ListServicesAsync().WaitAsync(timeout)).Contains("org.kde.StatusNotifierWatcher");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not look for a tray");
            return null;
        }
    }
}
