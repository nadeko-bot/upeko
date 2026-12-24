using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace upeko.ViewModels
{
    /// <summary>
    /// yt-dlp, which the bot uses to play music from YouTube and other sites.
    /// </summary>
    public class YtdlDepViewModel : DepViewModel
    {
        private const string BaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";

        public YtdlDepViewModel() : base("yt-dlp")
        {
        }

        // "-U" also keeps an existing yt-dlp up to date, which matters because sites change often.
        protected override async Task<DepStatus> InternalCheckAsync()
        {
            if (await RunAsync("yt-dlp", TimeSpan.FromSeconds(60), "-U") is null)
                return DepStatus.NotInstalled;

            var version = await RunAsync("yt-dlp", TimeSpan.FromSeconds(10), "--version");
            return DepStatus.Found("yt-dlp", version ?? string.Empty);
        }

        protected override async Task<bool> InternalInstallAsync()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var windowsDir = Path.Combine(PlatformSpecific.WindowsToolsDirectory, "yt-dlp");
                await DownloadProgramAsync(BaseUrl + "yt-dlp.exe", windowsDir, "yt-dlp.exe");
                PlatformSpecific.AddToUserPath(windowsDir);
                return true;
            }

            // The standalone builds do not need Python, unlike the plain "yt-dlp" zipapp.
            var asset = RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? "yt-dlp_macos"
                : RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                    ? "yt-dlp_linux_aarch64"
                    : "yt-dlp_linux";

            PlatformSpecific.MakeExecutable(
                await DownloadProgramAsync(BaseUrl + asset, PlatformSpecific.UnixToolsDirectory, "yt-dlp"));
            return true;
        }

        /// <summary>
        /// Replaces the program only after the download is complete.
        /// </summary>
        private static async Task<string> DownloadProgramAsync(string url, string folder, string fileName)
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, fileName);
            var tempPath = path + ".download";
            await DownloadToFileAsync(url, tempPath);
            File.Move(tempPath, path, overwrite: true);
            return path;
        }
    }
}
