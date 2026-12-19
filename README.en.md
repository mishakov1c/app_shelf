# AppShelf

[![Stable release](https://img.shields.io/github/v/release/mishakov1c/app_shelf)](https://github.com/mishakov1c/app_shelf/releases/latest)
[![Windows CI](https://github.com/mishakov1c/app_shelf/actions/workflows/build-windows.yml/badge.svg?branch=main)](https://github.com/mishakov1c/app_shelf/actions/workflows/build-windows.yml)
[![License](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

[Русская документация](README.md)

AppShelf is a native Windows desktop launcher and productivity workspace, written in C# and WPF. Organize applications, websites and folders in a flexible grid, manage reminders and collections, and keep useful tools in a single window.

**Stable releases: [GitHub Releases](https://github.com/mishakov1c/app_shelf/releases/latest).** Download the executable from [GitHub Releases](https://github.com/mishakov1c/app_shelf/releases). This project is licensed under GPL-3.0-only.

## New in [2.36.0](https://github.com/mishakov1c/app_shelf/releases/tag/2.36.0)

In free placement mode, open the group header menu and choose **Group anchors → Vertical → Bottom**. When you toggle fullscreen with F11, the group keeps its distance from the bottom panel if space allows. Add **Horizontal → Right** to anchor the group to the bottom right corner.

Quick settings let you switch between **Shared layout** and **Individual layout for this display**. Switching back to the shared layout preserves your individual layout. Existing groups keep their positions until you set anchors.

[Release history](CHANGELOG.md) · [Roadmap](ROADMAP.md)

## Getting started

1. Download and run `AppShelf.exe` on Windows 10 or 11 with .NET Framework 4.8.
2. Add applications, folders or websites with the Add menu or by dragging shortcuts into the window.
3. Organize tiles into groups. Click the magnifying glass or press Ctrl+F to search. Press Esc to clear the filter and close search.

The 2.26 series adds Russian and English interface languages. Open **Settings → Language**, choose English, Russian or the Windows language, save, then exit AppShelf completely and restart it. Existing profiles default to Russian. User-created names, reminder text and collection data are not translated. The host localizes plugin display names; independently installed plugins provide their own window and command translations.

To update, open **⋯ → Updates** (AppShelf, Plugins, Automatic checks). The About window displays installed version and license details. Official AppShelf, Clipboard and Network update metadata uses public JSON feeds without GitHub REST API requests. Installation is always manual.

## Features

- **Launcher:** application, folder and website shortcuts; grouped tiles; search; drag and drop; free-canvas layouts with separate monitor layouts and adaptive behavior.
- **Appearance:** dark interface, custom wallpapers, adjustable tile size, group opacity and a shared background opacity slider for the top and bottom panels, compact and detailed indicators.
- **Reminders:** one-time and recurring reminders, selected weekdays, quiet hours, snooze, completion history, JSON import/export. AppShelf must be running, including in the tray.
- **Timers** include countdown, Pomodoro and Tabata with the current and upcoming exercise.
- **Personal lists** support quantities, manual sorting and offline check marks. Sync your own devices via Mail.ru Cloud with a compatible [PocketHub](https://github.com/mishakov1c/PocketHub/releases) release. Sharing across accounts is not available yet.
- **Workout journal** tracks reps and weight per set, workout history and progress.
- **Cloud sync (beta):** [cloud setup](docs/cloud-connection.md) for reminders and the workout journal, with Mail.ru Cloud, WebDAV, or <img src="Assets/YandexDisk.png" alt="" width="24"> Yandex Disk.
- **Collections:** customizable fields, tags, images, random selection, confirmation history, shopping lists and wishlists; local storage and JSON import/export.
- **Weather:** 7-day forecasts from MET Norway or Open-Meteo, with local caching and attribution.
- **Plugins:** separate trusted packages (`.asplugin`) with API v1, command windows, indicators and widgets. [NetworkPlugin](https://github.com/mishakov1c/app_shelf_network/releases) is available separately.
- **Backups:** selective ZIP export and restore, optional automatic backups and backups before updates. You can use a Dropbox or OneDrive synchronized folder; AppShelf does not verify cloud uploads.
- **Updates:** manual and optional background checks for the core and plugins, stable and opt-in pre-release channels, verified downloads. Installation always requires user action.

## Plugins

Install only the tools you need. All three main plugins listed below are free, open source and distributed as separate `.asplugin` packages.

| Plugin / source code | Purpose | Download package |
| --- | --- | --- |
| [My Day (MyDayPlugin)](https://github.com/mishakov1c/app_shelf_myday) | Today's tasks: create, complete, reschedule, skip and restore; remaining-task indicator. | [Stable 0.1.5](https://github.com/mishakov1c/app_shelf_myday/releases/download/v0.1.5/MyDayPlugin-0.1.5.asplugin) · [All releases](https://github.com/mishakov1c/app_shelf_myday/releases) |
| [Clipboard (ClipboardPlugin)](https://github.com/mishakov1c/app_shelf_clipboard) | Local text and image history, search, favorites, pins and quick paste; Windows x64. | [Stable 0.5.6](https://github.com/mishakov1c/app_shelf_clipboard/releases/download/v0.5.6/ClipboardPlugin-0.5.6.asplugin) · [All releases](https://github.com/mishakov1c/app_shelf_clipboard/releases) |
| [Network (NetworkPlugin)](https://github.com/mishakov1c/app_shelf_network) | Reachability, latency and network diagnostics; Preview also adds VPN/TUN, exit country and public IP. | [Stable 1.0.3](https://github.com/mishakov1c/app_shelf_network/releases/download/v1.0.3/NetworkPlugin-1.0.3.asplugin) · [Preview 1.2.1](https://github.com/mishakov1c/app_shelf_network/releases/download/v1.2.1/NetworkPlugin-1.2.1.asplugin) · [All releases](https://github.com/mishakov1c/app_shelf_network/releases) |

Notes / Stocks are [API demonstration packages in AppShelf releases](https://github.com/mishakov1c/app_shelf/releases/latest); Stocks uses simulated quotes.

Download a trusted `.asplugin` package, open **⋯ → Plugin manager**, install it and explicitly enable it. Add its bottom-panel indicator if desired. Subsequent updates are available in AppShelf's update center. Previews are a separate optional channel.

Plugins run with your Windows user privileges, not in a security sandbox. Clipboard history is local and unencrypted. Avoid recording secrets.

[Plugin directory and installation](docs/plugins.md) · [Architecture and API](docs/plugin-architecture.md)

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+O | Add an application |
| Ctrl+F | Search |
| Ctrl+Alt+Space | Show or hide AppShelf |

Use Exit in the system tray to quit completely.

## Data and safety

AppShelf saves its profile in `%APPDATA%\AppShelf`, separately from the executable. Configuration and collection data are local. External network requests are used by optional weather, update and website icon features. Plugins run with your Windows account permissions; only install packages from trusted sources. Backup ZIPs are not encrypted.

## Build from source

Clone the repository and build with the Windows .NET Framework compiler:

```cmd
git clone https://github.com/mishakov1c/app_shelf.git
cd app_shelf
Build-AppShelf.cmd --no-start --no-pause
```

The result is `AppShelf.exe` in the repository root. For an optional self-contained Windows x64 build with the .NET 8 SDK, run `Publish-SelfContained.cmd`.

Automated Windows regression scripts are in [tests/](tests/). Run them with Windows PowerShell 5.1 in STA mode after building. Release workflows validate the executable and run regression tests before publication.

## Documentation and license

- [Release history](CHANGELOG.md) and [roadmap](ROADMAP.md)
- [Plugin architecture and API](docs/plugin-architecture.md)
- [Update documentation](docs/github-updates.md)
- [Third-party notices, including Lucide icons](docs/THIRD-PARTY-NOTICES.md)
- [Full Russian documentation](docs/user-guide.md)

AppShelf is distributed under the GNU General Public License version 3 only ([LICENSE](LICENSE)). Third-party weather data, Lucide icons and user-provided images have their own terms. Copyright © 2026 mishakov1c.
