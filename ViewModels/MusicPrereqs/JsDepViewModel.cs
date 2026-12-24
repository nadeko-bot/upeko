using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using upeko.Services;

namespace upeko.ViewModels
{
    /// <summary>
    /// A JavaScript runtime, which yt-dlp needs for YouTube. Any of deno, bun or node counts;
    /// upeko installs deno.
    /// </summary>
    public class JsDepViewModel : DepViewModel
    {
        public JsDepViewModel() : base("js")
        {
        }

        protected override async Task<DepStatus> InternalCheckAsync()
        {
            foreach (var runtime in new[] { "deno", "bun", "node" })
            {
                if (await RunAsync(runtime, TimeSpan.FromSeconds(10), "--version") is not { } output)
                    continue;

                var newest = runtime == "deno" && PlatformSpecific.IsInstalledByUpeko("deno")
                    ? await GetNewestDenoAsync()
                    : null;
                // Deno has a release almost each week. Most of them change only the third number.
                return DepStatus.Found(runtime, output, newest, ignorePatch: true);
            }

            return DepStatus.NotInstalled;
        }

        private static async Task<string?> GetNewestDenoAsync()
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                return ToolVersion.Read(await Http.GetStringAsync("https://dl.deno.land/release-latest.txt", cts.Token));
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                Log.Warning(ex, "Failed to check for a new deno version");
                return null;
            }
        }

        protected override async Task<bool> InternalInstallAsync()
        {
            var arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "x86_64",
                Architecture.Arm64 => "aarch64",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported architecture: {RuntimeInformation.ProcessArchitecture}")
            };

            var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            string target;
            if (isWindows)
                target = $"{arch}-pc-windows-msvc";
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                target = $"{arch}-apple-darwin";
            else
                target = $"{arch}-unknown-linux-gnu";

            var zipUrl = $"https://github.com/denoland/deno/releases/latest/download/deno-{target}.zip";

            var targetDir = isWindows
                ? Path.Combine(PlatformSpecific.WindowsToolsDirectory, "deno")
                : PlatformSpecific.UnixToolsDirectory;

            var fileName = isWindows ? "deno.exe" : "deno";
            var tempDir = Path.Combine(targetDir, $".upeko-deno-{Guid.NewGuid()}");
            var zipPath = Path.Combine(Path.GetTempPath(), $"upeko-deno-{Guid.NewGuid()}.zip");
            try
            {
                await DownloadToFileAsync(zipUrl, zipPath);

                var works = await Task.Run(() =>
                {
                    ZipFile.ExtractToDirectory(zipPath, tempDir);
                    var newFile = Path.Combine(tempDir, fileName);
                    PlatformSpecific.MakeExecutable(newFile);
                    if (!Works(newFile, "--version"))
                        return false;

                    PlatformSpecific.ReplaceProgram(newFile, Path.Combine(targetDir, fileName));
                    return true;
                });
                if (!works)
                    return false;
            }
            finally
            {
                DeleteTemp(zipPath);
                DeleteTemp(tempDir);
            }

            PlatformSpecific.AddToUserPath(targetDir);
            return true;
        }
    }
}
