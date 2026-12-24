using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;
using upeko.Services;

namespace upeko.ViewModels
{
    /// <summary>
    /// A program the bot's music features need (ffmpeg, yt-dlp, a JavaScript runtime).
    /// </summary>
    public abstract partial class DepViewModel : ViewModelBase
    {
        protected static readonly HttpClient Http = new()
        {
            DefaultRequestHeaders = { { "User-Agent", "Upeko" } },
            Timeout = TimeSpan.FromMinutes(10),
        };

        public string DisplayName { get; }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsNotInstalled), nameof(IsUpdateAvailable), nameof(StatusString),
            nameof(Tooltip))]
        private DepStatus _status = DepStatus.Checking;

        public bool IsNotInstalled => Status.State == DepState.NotInstalled;
        public bool IsUpdateAvailable => Status.State == DepState.UpdateAvailable;

        /// <summary>
        /// The program and its version, for example "deno 2.9.10".
        /// </summary>
        public string Label => $"{Status.Program ?? DisplayName} {Status.Version}".TrimEnd();

        /// <summary>
        /// Why the last install failed, when there is something more useful to say than "it failed".
        /// </summary>
        public string? LastError { get; protected set; }

        public string StatusString => Status.State switch
        {
            DepState.Installed => "installed",
            DepState.UpdateAvailable => "update",
            DepState.NotInstalled => "missing",
            _ => "checking"
        };

        public string Tooltip => Status.State switch
        {
            DepState.Installed => string.Format(Loc["Dep_TipInstalled"], Label),
            DepState.UpdateAvailable => string.Format(Loc["Dep_TipUpdate"], Label, Status.NewVersion),
            DepState.NotInstalled => string.Format(Loc["Dep_TipMissing"], DisplayName),
            _ => string.Format(Loc["Dep_TipChecking"], DisplayName),
        };

        protected DepViewModel(string displayName)
        {
            DisplayName = displayName;
            LocalizationService.Instance.LanguageChanged += () => OnPropertyChanged(nameof(Tooltip));
        }

        /// <summary>
        /// Installs a tool that is missing, or updates an old one. After a failure, the old one stays in use.
        /// </summary>
        public async Task<bool> InstallAsync()
        {
            if (!IsNotInstalled && !IsUpdateAvailable)
                return false;

            var before = Status;

            Log.Information("Installing dependency: {Name}", DisplayName);
            LastError = null;
            Status = DepStatus.Checking;

            var after = before;
            var success = false;
            try
            {
                if (await InternalInstallAsync())
                {
                    // Another copy of the tool can still be the one in use.
                    after = await InternalCheckAsync();
                    success = after.State == DepState.Installed
                              && !ToolVersion.IsOlder(after.Version, before.NewVersion, ignorePatch: true);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to install {Name}", DisplayName);
            }

            Status = success ? after : before;
            Log.Information("Dependency {Name} install result: {Status}, {Version}", DisplayName, StatusString,
                after.Version);
            return success;
        }

        public async Task CheckAsync()
        {
            Status = DepStatus.Checking;
            DepStatus newStatus;
            try
            {
                newStatus = await InternalCheckAsync();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to check {Name}", DisplayName);
                newStatus = DepStatus.NotInstalled;
            }

            Status = newStatus;
            Log.Information("Dependency {Name}: {Status}, {Version}", DisplayName, StatusString, Status.Version);
        }

        protected abstract Task<DepStatus> InternalCheckAsync();
        protected abstract Task<bool> InternalInstallAsync();

        /// <summary>
        /// What the program prints, or null if it is missing or does not start. A program that is still running after the timeout
        /// counts as found, with an empty output.
        /// </summary>
        protected static async Task<string?> RunAsync(string name, TimeSpan timeout, params string[] args)
        {
            if (PlatformSpecific.FindTool(name) is not { } path)
                return null;

            var psi = PlatformSpecific.ToolStartInfo(path, args);
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;

            Process? process;
            try
            {
                process = Process.Start(psi);
            }
            catch (Win32Exception)
            {
                return null;
            }

            if (process is null)
                return null;

            using (process)
            {
                var output = new StringBuilder();
                process.OutputDataReceived += (_, e) => output.AppendLine(e.Data);
                // Drain the errors too, so a chatty tool cannot block on a full pipe.
                process.ErrorDataReceived += (_, _) => { };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                using var cts = new CancellationTokenSource(timeout);
                try
                {
                    await process.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    return string.Empty;
                }

                return output.ToString();
            }
        }

        /// <summary>
        /// True if a program that was just downloaded works on this system.
        /// </summary>
        protected static bool Works(string path, string versionArg)
        {
            using var process = Process.Start(PlatformSpecific.ToolStartInfo(path, versionArg))!;
            if (process.WaitForExit(TimeSpan.FromSeconds(30)))
                return process.ExitCode == 0;

            process.Kill();
            return false;
        }

        /// <summary>
        /// Deletes a temporary file or folder. A virus scanner can lock a new file for a moment on Windows, and
        /// that must not turn a good install into a failed one.
        /// </summary>
        protected static void DeleteTemp(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, true);
                else
                    File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning(ex, "Failed to delete {Path}", path);
            }
        }

        protected static async Task DownloadToFileAsync(string url, string path)
        {
            await using var stream = await Http.GetStreamAsync(url);
            await using var fs = new FileStream(path, FileMode.Create);
            await stream.CopyToAsync(fs);
        }
    }
}

public enum DepState
{
    Checking,
    NotInstalled,
    UpdateAvailable,
    Installed,
}

/// <param name="Program">The program that was found, for example "deno".</param>
/// <param name="Version">Null when the program prints no version that upeko can read.</param>
/// <param name="NewVersion">The version that upeko offers, if any.</param>
public sealed record DepStatus(DepState State, string? Program = null, string? Version = null, string? NewVersion = null)
{
    public static readonly DepStatus Checking = new(DepState.Checking);
    public static readonly DepStatus NotInstalled = new(DepState.NotInstalled);

    /// <param name="newest">The newest version, or null when upeko must not offer it or does not know it.</param>
    /// <param name="ignorePatch">Offer no update when only the third number is higher.</param>
    public static DepStatus Found(string program, string output, string? newest = null, bool ignorePatch = false)
    {
        var version = ToolVersion.Read(output);
        return ToolVersion.IsOlder(version, newest, ignorePatch)
            ? new DepStatus(DepState.UpdateAvailable, program, version, newest)
            : new DepStatus(DepState.Installed, program, version);
    }
}
