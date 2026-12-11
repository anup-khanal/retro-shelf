# RetroShelf for macOS

A native macOS game library for loading games onto a MicroSD card for the Evercade™ with an EverSD cartridge.
It is based on the open-source [EverLoader](https://github.com/EverSD-Cart/EverLoader) (GPL-3.0), with a new interface built around your box art.

[![Latest release](https://img.shields.io/github/v/release/anup-khanal/retro-shelf)](https://github.com/anup-khanal/retro-shelf/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/anup-khanal/retro-shelf/total)](https://github.com/anup-khanal/retro-shelf/releases)

![Your library as a cover grid](docs/screenshots/library.png)

## Screenshots

| Game details | Artwork |
|---|---|
| ![Game details with description, genre and release date](docs/screenshots/game-details.png) | ![Banner and box art in every size the Evercade uses](docs/screenshots/artwork.png) |

**Fetching game info:** select games and click **Fetch Info**. Each cover shows a spinner, then its box art appears as soon as it's downloaded.

![Covers filling in while game info is fetched](docs/screenshots/fetching.png)

## What's different from EverLoader
- **Cover grid library** with box art, platform badges, year and genre. Games without art get generated cover tiles.
- **Sidebar** with smart filters (Recently Added, On MicroSD, Missing Box Art/Banner/Description), per-platform shelves, and live counts.
- **Detail drawer** with a banner hero area and tabs for Details, Artwork, Find Info (TheGamesDB search) and Emulator & button labels.
- **One-click MicroSD toggle** on every cover (or select games and press Space).
- **MicroSD auto-detection**: inserting an EverSD card selects it automatically. After a sync you're offered **Eject**.
- Drop ROM files *or whole folders* anywhere on the window. Drop images onto artwork slots.
- **Import from MicroSD**: when a card has games that aren't in your library (for example ones added by another tool or another computer),
  RetroShelf offers to import them: ROMs, artwork, game info, emulator choice and BIOS files are copied from the card.
  You can also use **MicroSD → Import Games from MicroSD** or the button in the MicroSD panel. Nothing on the card changes.
- macOS details: native menu bar, dark UI, macOS `._` metadata files are cleaned off the card after sync.
- "Create folder on MicroSD" is reimplemented in C#, so it no longer needs `cmd.exe` or ImageMagick.

The sync logic (card layout, cores, BIOS files, RetroArch scripts, multi-disc `.m3u`, arcade `.cue`) is carried over from EverLoader unchanged, so cards stay compatible.

## Install
Download the DMG from [Releases](https://github.com/anup-khanal/retro-shelf/releases): `arm64` for Apple Silicon, `x64` for Intel.
Open it and drag RetroShelf to Applications.
The app is ad-hoc signed, not notarized. The first time, macOS blocks it: try to open it once, then go to
**System Settings → Privacy & Security** and click **Open Anyway**.

## EverLoader and EverSD
RetroShelf works with the **EverSD**, a MicroSD cartridge for the Evercade™ made by the EverSD team ([eversd.com](https://eversd.com)).
The EverSD team also makes **[EverLoader](https://github.com/EverSD-Cart/EverLoader)**, an open-source (GPL-3.0) Windows app
for loading games onto the card. RetroShelf is a macOS app built on EverLoader's code. It writes cards in the same layout, so
a card made with either app works with the other.

- **Supported systems:** see EverLoader's [supported systems list](https://github.com/EverSD-Cart/EverLoader/blob/main/Docs/SUPPORTED_SYSTEMS.md).
- **Help and news:** [eversd.com](https://eversd.com) and the EverSD Discord.

The app itself doesn't name EverSD or Evercade. This section is where they're credited.

### RetroArch
Some systems run on RetroArch instead of the cartridge's built-in emulators. RetroShelf tells you when a marked game needs it.
Download **RetroArch for EverSD** from [eversd.com/downloads](https://eversd.com/downloads) and extract it to the root of the
MicroSD card, so there is a `retroarch` folder at the top level.

## TheGamesDB API key
Box art, descriptions and banners come from TheGamesDB.net. There is no shared key (the EverSD team keeps EverLoader's key private), so use
**Settings → TheGamesDB API Key…** to enter your own, then restart. You can also put a `secrets.json` next to the
project before building to embed a key:
```json
{ "Secrets": { "TheGamesDBApi_ApiKey": "YOUR_KEY" } }
```

## ScreenScraper
RetroShelf can also fetch game info and artwork from [ScreenScraper.fr](https://www.screenscraper.fr/), which matches games by
the exact ROM file (checksum) and has good coverage of obscure and homebrew games.

1. Request a developer ID and password for RetroShelf on the ScreenScraper forum. A free ScreenScraper user account is optional
   and raises your daily limit.
2. Enter them under **Settings → ScreenScraper Account…** (use **Test** to check them). They're stored in your macOS Keychain.
3. Pick **Settings → Game Info Source → ScreenScraper**, or switch the source in a game's **Find Info** tab.

Auto-fetch (on import, or **Library → Auto-scrape Selected**) applies exact ROM matches, and name matches only when there is one
clear result. ScreenScraper info is saved exactly like TheGamesDB info (same game fields and the same 474×666, 260×358, 112×157
box art and 1920×551 banner files), so the Evercade reads it the same way. Builders can embed a developer login with
`"ScreenScraper_DevId"` and `"ScreenScraper_DevPassword"` in `secrets.json`.

## Data
Your library lives in `~/Library/Application Support/RetroShelf/library/` (**Library → Show Library Folder in Finder**).
To migrate from Windows EverLoader, copy the contents of its `everloader_data` folder there. Image paths are fixed up automatically.
Set `EVERLOADER_DATA=/some/path` to use a different folder.

## Build
Requires the .NET 10 SDK.
```bash
./build-macos.sh          # arm64 + x64 .app bundles and DMGs in dist/
./build-macos.sh arm64    # one architecture only
dotnet run                # run from source
```

Disclaimer: RetroShelf, EverSD and EverLoader are not affiliated in any way with EVERCADE™. RetroShelf does not support or condone piracy.

## Download counts
The Downloads badge above shows the total across all releases. For a count per release and per file, run:

```bash
scripts/downloads.sh
```

It needs the [GitHub CLI](https://cli.github.com) (`gh`). Updates installed from inside the app count as downloads too, because the app downloads the same DMG files.

## Credits

- Based on [EverLoader](https://github.com/EverSD-Cart/EverLoader) (GPL-3.0).
- Console icons: [Retro game console icons](https://github.com/KyleBing/retro-game-console-icons) by KyleBing, licensed [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Resized to 128 px for RetroShelf.
