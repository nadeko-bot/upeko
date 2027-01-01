using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Serilog;
using upeko.Services;
using upeko.ViewModels;
using upeko.Views;

namespace upeko;

public partial class App : Application
{
    public static Window MainWindow { get; private set; } = null!;
    public static MainWindowViewModel? ViewModel { get; private set; }

    private TrayIcon? _trayIcon;
    private NativeMenuItem? _showItem;
    private NativeMenuItem? _exitItem;
    private readonly Dictionary<string, DateTime> _lastNotification = new();
    private bool _quitting;
    private static volatile bool _showRequested;
    private PosixSignalRegistration? _terminateSignal;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The language comes first, because the view model can show a message at once.
            var botRepository = new JsonBotRepository();
            LocalizationService.Instance.SetLanguage(botRepository.GetConfig().Language);

            ViewModel = new MainWindowViewModel(botRepository);

            MainWindow = new MainWindow
            {
                DataContext = ViewModel,
            };
            // Avalonia shows this window at startup. Without it, Upeko starts in the tray.
            if (_showRequested || desktop.Args?.Contains(AutoStart.BackgroundArgument) != true)
                desktop.MainWindow = MainWindow;

            // The window hides to the tray instead of closing, so only Quit() ends the app.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.ShutdownRequested += OnShutdownRequested;
            if (!OperatingSystem.IsWindows())
                _terminateSignal = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnTerminateSignal);

            AutoStart.Instance.CorrectPath();

            SetupTrayIcon();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTrayIcon()
    {
        _showItem = new NativeMenuItem();
        _showItem.Click += (_, _) => ShowMainWindow();

        _exitItem = new NativeMenuItem();
        _exitItem.Click += (_, _) => ExitApplication();

        var menu = new NativeMenu();
        menu.Items.Add(_showItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_exitItem);

        _trayIcon = new TrayIcon
        {
            Menu = menu,
            IsVisible = true
        };

        UpdateTrayText();
        LocalizationService.Instance.LanguageChanged += UpdateTrayText;

        try
        {
            _trayIcon.Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://upeko/Assets/upeko.ico")));
        }
        catch
        {
            // Icon may not load in all environments
        }

        _trayIcon.Clicked += (_, _) => ShowMainWindow();

        // Since Avalonia 12, only an icon in this list shows.
        TrayIcon.SetIcons(this, [_trayIcon]);
    }

    /// <summary>
    /// Tells the user where Upeko is after its window closed.
    /// </summary>
    public async Task NotifyHiddenAsync()
    {
        var loc = LocalizationService.Instance;
        var hasTray = !OperatingSystem.IsLinux() || await LinuxDesktop.HasTrayAsync() != false;
        if (!hasTray)
            Log.Warning("This desktop has no tray, so the window only comes back when the user opens Upeko again");
        SendSystemNotification(loc["Tray_Tooltip"], loc[hasTray ? "Tray_MinimizedNotification" : "Tray_NoTrayNotification"]);
    }

    private void UpdateTrayText()
    {
        var loc = LocalizationService.Instance;
        if (_showItem is not null) _showItem.Header = loc["Tray_Show"];
        if (_exitItem is not null) _exitItem.Header = loc["Tray_Exit"];
        if (_trayIcon is not null) _trayIcon.ToolTipText = loc["Tray_Tooltip"];
    }

    public void ShowMainWindow()
    {
        // Null until the framework is initialized.
        if (MainWindow is null)
            return;

        MainWindow.Show();
        if (MainWindow.WindowState == WindowState.Minimized)
            MainWindow.WindowState = WindowState.Normal;
        MainWindow.Activate();
    }

    /// <summary>
    /// Called on a background thread when the user starts Upeko again while this one runs.
    /// </summary>
    public static void ShowFromAnotherInstance()
    {
        _showRequested = true;
        // Before the window exists, Dispatcher.UIThread could bind to this background thread. The startup reads the request.
        if (MainWindow is not null && Current is App app)
            Dispatcher.UIThread.Post(app.ShowMainWindow);
    }

    /// <summary>
    /// Exit from the tray menu. Asks first when bots are running.
    /// </summary>
    public void ExitApplication()
    {
        if (ViewModel is not null && !ViewModel.RequestExit())
        {
            ShowMainWindow();
            return;
        }

        Quit();
    }

    /// <summary>
    /// Ends the app without asking.
    /// </summary>
    public void Quit()
    {
        if (_quitting)
            return;
        _quitting = true;

        _trayIcon?.Dispose();
        _trayIcon = null;

        if (MainWindow is MainWindow mw)
            mw.ForceClose();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    /// <summary>
    /// The system shuts down, restarts or logs the user off.
    /// </summary>
    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        // On macOS, Quit in the Dock also comes here. Only MainWindow.OnClosing can tell the two apart, and
        // Avalonia does not call it for a window that was never open. Without a window, Quit can quit.
        if (OperatingSystem.IsMacOS() && sender is IClassicDesktopStyleApplicationLifetime { Windows.Count: > 0 })
            return;

        if (!TryStopForSystemShutdown())
            e.Cancel = true;
    }

    /// <summary>
    /// Linux and macOS can end a session with this signal. It reaches the bots at the same time.
    /// </summary>
    private void OnTerminateSignal(PosixSignalContext context)
    {
        context.Cancel = true;
        var requestedAt = DateTime.UtcNow;
        Dispatcher.UIThread.Post(async () =>
        {
            while (!TryStopForSystemShutdown(requestedAt))
                await Task.Delay(500);

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
        });
    }

    /// <summary>
    /// Stops the bots so that they start again with the next Upeko, and lets the window close.
    /// </summary>
    /// <param name="requestedAt">When the system asked, if that is not now.</param>
    /// <returns>False while the files of a bot are replaced.</returns>
    public bool TryStopForSystemShutdown(DateTime? requestedAt = null)
    {
        if (_quitting)
            return true;

        if (ViewModel?.IsInstallingBot == true)
            return false;

        Log.Information("The system asked Upeko to stop");
        _quitting = true;
        ViewModel?.StopBotsForSystemShutdown(requestedAt ?? DateTime.UtcNow);
        _trayIcon?.Dispose();
        _trayIcon = null;
        (MainWindow as MainWindow)?.AllowClose();
        return true;
    }

    public void SendSystemNotification(string title, string message)
    {
        // Limit each message on its own, so that the tray message does not hide an update message.
        if (_lastNotification.TryGetValue(message, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(5))
            return;

        _lastNotification[message] = DateTime.UtcNow;

        try
        {
            ProcessStartInfo psi;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                psi = new ProcessStartInfo("notify-send");
                psi.ArgumentList.Add(title);
                psi.ArgumentList.Add(message);
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                static string AppleScriptString(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
                psi = new ProcessStartInfo("osascript");
                psi.ArgumentList.Add("-e");
                psi.ArgumentList.Add($"display notification {AppleScriptString(message)} with title {AppleScriptString(title)}");
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                static string PsString(string s) => "'" + s.Replace("'", "''") + "'";
                var script = "[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null; " +
                             "$xml = [Windows.UI.Notifications.ToastNotificationManager]::GetTemplateContent([Windows.UI.Notifications.ToastTemplateType]::ToastText02); " +
                             "$text = $xml.GetElementsByTagName('text'); " +
                             $"$text[0].AppendChild($xml.CreateTextNode({PsString(title)})) | Out-Null; " +
                             $"$text[1].AppendChild($xml.CreateTextNode({PsString(message)})) | Out-Null; " +
                             "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('Upeko').Show([Windows.UI.Notifications.ToastNotification]::new($xml))";
                psi = new ProcessStartInfo("powershell");
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add(script);
            }
            else
            {
                return;
            }

            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            Process.Start(psi)?.Dispose();
        }
        catch
        {
            // best-effort
        }
    }
}
