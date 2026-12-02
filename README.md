# Metadata Fixer (Jellyfin plugin)

Does two things to music (songs, albums, music videos):

1. **Splits artists on `;`**: `Artist A; Artist B` becomes two separate artists, on both Artist and Album Artist.
2. **Removes fake years**: any year or release date of **1** or **1901** gets cleared, so it shows no year instead.

3. **Unreleased music uses file tags only**: anything inside a folder named `Unreleased` (at any depth, e.g.
   `Music/Unreleased/Artist/Album/`) is locked. Jellyfin still reads the audio files' own tags, cover art included,
   but never asks MusicBrainz or TheAudioDB about it. Everything else is treated as released and gets the normal
   online metadata.

All of these run automatically whenever Jellyfin adds or refreshes an item. So if a scan or metadata provider
writes the bad values back, they get removed again straight away.

Built for **Jellyfin 12.2** (.NET 10). If you upgrade Jellyfin later, change the `12.2.0` package versions in the
`.csproj` and `targetAbi` in `meta.json` to match, then rebuild.

## Build

**Option A (no installs):** push this folder to a GitHub repo. The included Action builds it.
Download the `MetadataFixer_1.0.0.0` artifact from the Actions tab.

**Option B (local):** install the .NET 10 SDK, then:

    dotnet publish -c Release -o out

## Install

1. Stop Jellyfin.
2. Make a folder `plugins/MetadataFixer_1.0.0.0` inside your Jellyfin data folder
   (Docker: `/config/plugins/`, Linux: `/var/lib/jellyfin/plugins/`, Windows: `%LOCALAPPDATA%\jellyfin\plugins\`).
3. Put `Jellyfin.Plugin.MetadataFixer.dll` and `meta.json` in it.
4. Start Jellyfin. Check that it's listed under Dashboard → Plugins.

## Fix what's already in your library

1. Dashboard → Scheduled Tasks → **Fix artists and bogus years** → Run.
2. Then run **Scan Media Library**. This makes Jellyfin create the new separate artist pages.

## Settings

Edit `plugins/configurations/Jellyfin.Plugin.MetadataFixer.xml` (created after the first run) and restart Jellyfin:

- `ArtistDelimiters`: each character is a separator. The default is `;`. For example, use `;/` to also split on `/`.
- `BogusYears`: years to wipe. The defaults are `1` and `1901`.
- `UnreleasedFolderName`: the folder name that marks music as unreleased. The default is `Unreleased`.
  Leave it empty to turn this off.

## Notes on unreleased vs released

- **If an unreleased album already picked up wrong online info,** run the scheduled task once (it locks it).
  Then on that album choose **Refresh metadata → Replace all metadata**. Because it's locked, only the file tags get re-read.
- **When an album comes out,** move it out of `Unreleased` and Jellyfin treats it as a new, released item.
  If it stays in the same place, uncheck **Lock this item** under Edit metadata.
- **Artist pages aren't locked,** since one artist can have both released and unreleased music.
- **For released albums,** a normal scan already keeps what's in the file tags and only fills gaps from online.
  **Replace all metadata** is the one action that lets online data overwrite the tags.
