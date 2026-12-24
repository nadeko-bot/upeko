using System;
using System.IO;
using System.Text.RegularExpressions;

namespace upeko.Services;

/// <summary>
/// Reads and compares the versions that ffmpeg, yt-dlp, deno, bun and node print.
/// </summary>
public static partial class ToolVersion
{
    // "ffmpeg version n9.1-7-gb19b76de55", "deno 2.9.10 (stable)", "v24.18.0". Nightly builds of ffmpeg have a
    // date or a commit number there, which does not match.
    [GeneratedRegex(@"(?:^|\s)[nv]?(\d+\.\d+(?:\.\d+)*)")]
    private static partial Regex VersionPattern();

    /// <summary>
    /// The version in the first line of the output, or null when it has none.
    /// </summary>
    public static string? Read(string output)
    {
        var firstLine = new StringReader(output.TrimStart()).ReadLine() ?? string.Empty;
        var match = VersionPattern().Match(firstLine);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// False also when one of the versions is unknown, so that nothing is offered by mistake.
    /// </summary>
    /// <param name="ignorePatch">Compare only the first two numbers.</param>
    public static bool IsOlder(string? version, string? newest, bool ignorePatch = false)
    {
        if (!Version.TryParse(version, out var current) || !Version.TryParse(newest, out var other))
            return false;

        return ignorePatch
            ? new Version(current.Major, current.Minor) < new Version(other.Major, other.Minor)
            : VersionUtil.Compare(version, newest) < 0;
    }
}
