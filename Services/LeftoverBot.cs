using System;
using System.Diagnostics;
using System.IO;
using Serilog;
using upeko.Models;

namespace upeko.Services;

/// <summary>
/// Finds and stops a bot that still runs because upeko crashed or was killed. Upeko cannot read the output of
/// such a bot, and a second copy with the same token would answer each command twice.
/// </summary>
public static class LeftoverBot
{
    // Linux gives the start time relative to the boot, so two programs can read slightly different times.
    // After a larger change of the system clock the times do not match, and the old process keeps running.
    private static readonly TimeSpan StartTimeTolerance = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Saves which process runs the bot. The values can stay after the bot stops, because
    /// <see cref="Stop"/> compares the start time too.
    /// </summary>
    public static void Remember(BotModel bot, Process process)
    {
        try
        {
            bot.ProcessId = process.Id;
            bot.ProcessStartedAt = process.StartTime.ToUniversalTime();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read the start time of bot {BotName}", bot.Name);
            bot.ProcessId = null;
            bot.ProcessStartedAt = null;
        }
    }

    /// <summary>
    /// Stops the process of the last session, if it still runs. The system gives the ID of a process that ended
    /// to another program, so the name and the start time must match too.
    /// </summary>
    /// <returns>True when a process was stopped.</returns>
    public static bool Stop(BotModel bot, string? processName = null)
    {
        if (bot.ProcessId is not { } id || bot.ProcessStartedAt is not { } startedAt)
            return false;

        processName ??= Path.GetFileNameWithoutExtension(PlatformSpecific.GetExecutableName());

        Process process;
        try
        {
            process = Process.GetProcessById(id);
        }
        catch (ArgumentException)
        {
            return false;
        }

        using (process)
        {
            try
            {
                if (!string.Equals(process.ProcessName, processName, StringComparison.OrdinalIgnoreCase)
                    || (process.StartTime.ToUniversalTime() - startedAt.ToUniversalTime()).Duration() > StartTimeTolerance)
                    return false;

                Log.Warning("Bot {BotName} still runs from the last session, stopping it", bot.Name);
                process.Kill(entireProcessTree: true);
                if (process.WaitForExit(TimeSpan.FromSeconds(5)))
                    return true;

                Log.Warning("Bot {BotName} from the last session did not stop", bot.Name);
                return false;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not check or stop bot {BotName} from the last session", bot.Name);
                return false;
            }
        }
    }
}
