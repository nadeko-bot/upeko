# Upeko - NadekoBot Installer

Upeko is a desktop app that installs, updates and runs [NadekoBot](https://nadeko.bot) for you.
It works on Windows, macOS and Linux and is built with .NET 10 and Avalonia UI.

## Download

Get the latest build for your system from the [releases page](https://github.com/nadeko-bot/upeko/releases/latest).

| System | File |
| --- | --- |
| Windows | `upeko-win-x64.exe` (or `upeko-win-arm64.exe`) |
| macOS | `upeko-osx-arm64.app.zip` for Apple Silicon, `upeko-osx-x64.app.zip` for Intel; needs macOS 12 or later |
| Linux | `upeko-linux-x64` (or `upeko-linux-arm64`); run `chmod +x` on it first; needs glibc 2.27 or later |

## Features

- **Several bots**: install and manage any number of NadekoBot instances from one window.
- **Bot token**: paste the token on the bot page. Upeko does not start a bot that has no token.
- **Updates**: Upeko checks for a new NadekoBot version at startup and every 6 hours, and sends a notification. Update with one click, also while the bot runs: the bot stays online during the download and starts again on the new version. Your `data` folder (creds, database, configs) is kept.
- **What's new**: a strip above the bot list shows the first changes of a new NadekoBot version. Its **What's new** button opens the full changelog since your version.
- **Log**: the bot page shows the last 500 lines of the bot's output, with a Copy button. When a bot stops by itself, Upeko shows its last error.
- **Music tools**: install and update ffmpeg, yt-dlp and a JavaScript runtime (deno) from the top bar.
- **Runs in the background**: closing the window keeps Upeko in the system tray, and bots that were running start again the next time Upeko opens. If you start Upeko again, the window of the running Upeko opens. On Linux, the icon needs a desktop with a tray, for example KDE, the `tray` module of Waybar, or GNOME with the AppIndicator extension.
- **Start with your computer**: turn on **Start Upeko when I log in** in **Settings**. Upeko opens in the tray after you log in, waits up to 5 minutes for the internet connection and starts the bots that were running. Bots that you stopped stay off. Your bots are offline until you log in. Window managers such as Hyprland, Sway and i3 do not start programs by themselves, so Settings shows a command to add to their config.
- **Light and dark theme**, and 7 languages, in **Settings**: English, Français, Deutsch, Español, Polski, Русский, 中文.

## Don't want to host it yourself?

[NadeKloud](https://cloud.nadeko.bot/?ref=upeko&utm_source=upeko&utm_medium=readme) is managed NadekoBot hosting from Nadeko's developer: your own bot online 24/7, with updates and nightly backups handled for you. It has a free trial, and you can import the `data` folder of a bot you already run.

## First launch

1. Start Upeko.
2. Click **Add Instance**. Upeko creates a bot in `Documents/upeko/<bot name>`. Open the bot and click **Browse** to pick another folder.
3. Click **Download & Install**.
4. Paste your bot's token in **Bot token** and click **Save**. The [creds guide](https://docs.nadeko.bot/creds-guide) tells how to get a token.
5. Click **Start**.
6. Click **creds.yml** under *Shortcuts* to set the other fields, for example your owner ID.

### Music

The dots at the top right show whether **ffmpeg**, **yt-dlp** and a **js** runtime (deno, bun or node) are installed. Green means installed, orange means that an update is available, and red means missing. Point at a dot to see the version. Click an orange or red one to update or install it.

Upeko checks the versions when it starts. It offers updates only for ffmpeg and deno in the folders where it installs them (see below), not for copies from a package manager or in other folders. yt-dlp updates itself each time Upeko starts.

- On Windows they go to `%LOCALAPPDATA%\upeko\tools`, and Upeko puts them first in your user `PATH`. Upeko 1.4.0 and older used `C:\ffmpeg`, `C:\yt-dlp` and `C:\deno`. Tools that are there keep working. An update goes to the new folder, and Upeko does not delete the old one.
- On Linux they go to `~/.local/bin`. The ffmpeg that Upeko installs needs glibc 2.28 or later. On an older system, install ffmpeg with your package manager.
- On macOS, Upeko installs yt-dlp and deno. Install ffmpeg yourself with `brew install ffmpeg`.

## Where Upeko keeps its files

| What | Where |
| --- | --- |
| Settings and bot list | `Documents/upeko/upeko.json`, with backups `upeko.json.bak.1` to `.bak.5` |
| Logs | `Documents/upeko/logs/` |
| Changelog of the latest NadekoBot release | `Documents/upeko/cache/` |
| Entry that starts Upeko when you log in | Windows: `Upeko` in the registry key `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. macOS: `~/Library/LaunchAgents/bot.nadeko.upeko.plist`. Linux: `~/.config/autostart/upeko.desktop` |
| Lock file that stops a second Upeko | `Documents/upeko/upeko.lock` |
| Previous version of a bot after an update | `.old-<bot name>` next to the bot's folder |
| Previous version that Upeko 1.3.0 or older made, or that possibly holds data that a bot lost. Upeko never deletes it. When your bot has all its data, you can delete it | `.old-<bot name>-kept-<number>` next to the bot's folder |

Removing an instance in Upeko does not delete the bot's folder.

## Development

You need the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (a newer SDK works too).

```bash
git clone https://github.com/nadeko-bot/upeko.git
cd upeko
dotnet run
```

Run the tests with `dotnet run --project tests`.

Release builds are trimmed single-file executables. Before a release, check that a trimmed build still works:

```bash
dotnet publish -c Release -r linux-x64 --self-contained -o publish
```

Pushing a tag (for example `1.2.0`) makes the GitHub workflow build all platforms and publish a release.

### Project structure

- `Views/`: Avalonia views (`.axaml`)
- `ViewModels/`: view models; most of the app's logic lives here
- `ViewModels/MusicPrereqs/`: ffmpeg, yt-dlp and deno checks and installers
- `Services/`: NadekoBot downloads and updates (`UpdateChecker`), settings (`JsonBotRepository`), translations
- `Assets/Lang/`: UI strings, one file per language. Add a new string to every file.
- `tests/`: tests of the bot install, its backups and the import from the old updater
- `packaging/`: macOS app bundle and Linux `.desktop` files

## Help

Ask in the `#help` channel of the [NadekoBot Discord](https://discord.nadeko.bot).

Nadeko is free and open source. If you'd like to help, you can [support it on Patreon](https://patreon.com/join/nadekobot).

## License

GPLv3. See [LICENSE.md](LICENSE.md).
