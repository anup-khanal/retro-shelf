# RetroShelf for macOS

A native macOS game library for loading games onto a MicroSD card for the Evercade™ with an EverSD cartridge.
It is based on the open-source [EverLoader](https://github.com/EverSD-Cart/EverLoader) (GPL-3.0), with a new interface built around your box art.

![Library](docs/screenshot-library.png)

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

## TheGamesDB API key
Box art, descriptions and banners come from TheGamesDB.net. The EverSD team keeps its key private, so use
**Settings → TheGamesDB API Key…** to enter your own, then restart. You can also put a `secrets.json` next to the
project before building to embed a key:
```json
{ "Secrets": { "TheGamesDBApi_ApiKey": "YOUR_KEY" } }
```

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

Disclaimer: EverSD, EverLoader and RetroShelf are not affiliated in any way with EVERCADE™. EverSD does not support or condone piracy.
