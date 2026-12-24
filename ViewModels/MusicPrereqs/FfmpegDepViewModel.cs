using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace upeko.ViewModels
{
    /// <summary>
    /// ffmpeg, which the bot uses to stream audio.
    /// </summary>
    public class FfmpegDepViewModel : DepViewModel
    {
        // Each version has its own folder on Windows. When you raise it, the old folder stays, because a bot that
        // runs since before the update still uses it.
        private const string Version = "9.1";
        private const string WindowsBuild = "ffmpeg-" + Version + "-essentials_build";
        private const string WindowsUrl =
            "https://github.com/GyanD/codexffmpeg/releases/download/" + Version + "/" + WindowsBuild + ".zip";

        private const string LinuxUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download";
        // The project keeps the last build of each month for two years, and other builds for two weeks.
        private const string LinuxBuild = "autobuild-2026-11-30-12-45/ffmpeg-n" + Version + "-7-gb19b76de55";

        public FfmpegDepViewModel() : base("ffmpeg")
        {
        }

        protected override async Task<DepStatus> InternalCheckAsync()
        {
            if (await RunAsync("ffmpeg", TimeSpan.FromSeconds(10), "-version") is not { } output)
                return DepStatus.NotInstalled;

            // Upeko does not install ffmpeg on macOS, so a copy in ~/.local/bin is the user's there.
            var canUpdate = !RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                            && PlatformSpecific.IsInstalledByUpeko("ffmpeg");
            return DepStatus.Found("ffmpeg", output, canUpdate ? Version : null);
        }

        protected override async Task<bool> InternalInstallAsync()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return await InstallWindowsAsync();

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                // The static builds below are Linux-only and there is no official macOS build to fetch.
                LastError = Loc["Toast_FfmpegMacBrew"];
                return false;
            }

            return await InstallLinuxAsync();
        }

        private static async Task<bool> InstallWindowsAsync()
        {
            var ffmpegPath = Path.Combine(PlatformSpecific.WindowsToolsDirectory, "ffmpeg");
            var buildPath = Path.Combine(ffmpegPath, WindowsBuild);
            var binPath = Path.Combine(buildPath, "bin");
            var zipPath = Path.Combine(Path.GetTempPath(), $"upeko-ffmpeg-{Guid.NewGuid()}.zip");
            try
            {
                await DownloadToFileAsync(WindowsUrl, zipPath);

                var works = await Task.Run(() =>
                {
                    if (Directory.Exists(buildPath))
                        Directory.Delete(buildPath, true);
                    Directory.CreateDirectory(ffmpegPath);

                    ZipFile.ExtractToDirectory(zipPath, ffmpegPath);
                    return Works(Path.Combine(binPath, "ffmpeg.exe"), "-version");
                });
                if (!works)
                    return false;
            }
            finally
            {
                DeleteTemp(zipPath);
            }

            PlatformSpecific.AddToUserPath(binPath);
            return true;
        }

        private static async Task<bool> InstallLinuxAsync()
        {
            var arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "linux64",
                Architecture.Arm64 => "linuxarm64",
                _ => throw new PlatformNotSupportedException(
                    $"Unsupported architecture: {RuntimeInformation.ProcessArchitecture}")
            };

            var targetDir = PlatformSpecific.UnixToolsDirectory;
            Directory.CreateDirectory(targetDir);

            await using var stream = await OpenLinuxBuildAsync(arch);
            // The unpacking is not async and takes as long as the download.
            return await Task.Run(() => ExtractTools(stream, targetDir));
        }

        private static async Task<Stream> OpenLinuxBuildAsync(string arch)
        {
            try
            {
                return await Http.GetStreamAsync($"{LinuxUrl}/{LinuxBuild}-{arch}-gpl-{Version}.tar.xz");
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                // This address always has the newest build, but no files while the project replaces them each day.
                return await Http.GetStreamAsync($"{LinuxUrl}/latest/ffmpeg-master-latest-{arch}-gpl.tar.xz");
            }
        }

        /// <summary>
        /// Puts ffmpeg and ffprobe from the archive into the folder. A failure keeps the files that are there.
        /// </summary>
        private static bool ExtractTools(Stream archive, string targetDir)
        {
            // These archives need 256 MiB. The default limit is 64 MiB.
            DictionarySizeLimits.Lzma2 = 256L * 1024 * 1024;

            var tempDir = Path.Combine(targetDir, $".upeko-ffmpeg-{Guid.NewGuid()}");
            Directory.CreateDirectory(tempDir);
            try
            {
                using var reader = ReaderFactory.OpenReader(archive, new ReaderOptions());
                var found = 0;
                while (found < 2 && reader.MoveToNextEntry())
                {
                    if (reader.Entry.IsDirectory)
                        continue;

                    var fileName = Path.GetFileName(reader.Entry.Key);
                    if (fileName is not ("ffmpeg" or "ffprobe"))
                        continue;

                    var tempPath = Path.Combine(tempDir, fileName);
                    reader.WriteEntryToFile(tempPath, new ExtractionOptions { Overwrite = true });
                    PlatformSpecific.MakeExecutable(tempPath);
                    found++;
                }

                // The builds need glibc 2.28, which is newer than the version that upeko needs.
                if (found < 2 || !Works(Path.Combine(tempDir, "ffmpeg"), "-version"))
                    return false;

                foreach (var file in Directory.GetFiles(tempDir))
                    File.Move(file, Path.Combine(targetDir, Path.GetFileName(file)), true);

                return true;
            }
            finally
            {
                DeleteTemp(tempDir);
            }
        }
    }
}
