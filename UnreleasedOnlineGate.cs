using System;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.BaseItemManager;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>
/// Jellyfin asks this before every automatic online lookup. Songs and albums in an "Unreleased" folder whose files
/// carry their own tags are refused, so only the files' metadata is used. Untagged ones may still be looked up.
/// Identify and "Edit images" don't ask, so choosing something online by hand still works.
/// </summary>
public class UnreleasedOnlineGate : BaseItemManager, IBaseItemManager
{
    // Covers embedded in the files, and album covers made from the songs. Jellyfin only passes the provider's name here.
    private static readonly string[] OfflineImageProviders = { "Image Extractor", "Dynamic Image Provider" };

    public UnreleasedOnlineGate(IServerConfigurationManager configurationManager)
        : base(configurationManager)
    {
    }

    bool IBaseItemManager.IsMetadataFetcherEnabled(BaseItem baseItem, TypeOptions? libraryTypeOptions, string name)
        => !UsesFileTagsOnly(baseItem) && IsMetadataFetcherEnabled(baseItem, libraryTypeOptions, name);

    bool IBaseItemManager.IsImageFetcherEnabled(BaseItem baseItem, TypeOptions? libraryTypeOptions, string name)
        => (OfflineImageProviders.Contains(name, StringComparer.OrdinalIgnoreCase) || !UsesFileTagsOnly(baseItem))
           && IsImageFetcherEnabled(baseItem, libraryTypeOptions, name);

    private static bool UsesFileTagsOnly(BaseItem item)
    {
        if (item is not (Audio or MusicAlbum)
            || !Fixer.IsInUnreleasedFolder(item.Path, (Plugin.Instance?.Configuration ?? new PluginConfiguration()).UnreleasedFolderName))
        {
            return false;
        }

        if (item is Audio song)
        {
            return HasTagsOrUnread(song);
        }

        // Jellyfin reads an album's songs before the album itself; no songs yet means wait for them.
        var songs = ((MusicAlbum)item).Tracks.ToList();
        return songs.Count == 0 || songs.Any(HasTagsOrUnread);
    }

    /// <summary>True when the file has tags, or hasn't been read yet: the file always goes first.</summary>
    internal static bool HasTagsOrUnread(Audio song)
        => song.RunTimeTicks is null
           || !string.IsNullOrWhiteSpace(song.Album)
           || song.Artists.Any(a => !string.IsNullOrWhiteSpace(a))
           || song.AlbumArtists.Any(a => !string.IsNullOrWhiteSpace(a))
           || song.Genres.Any(g => !string.IsNullOrWhiteSpace(g))
           // Without a title tag Jellyfin names the song after its file.
           || !string.Equals(song.Name, Path.GetFileNameWithoutExtension(song.Path), StringComparison.Ordinal);
}
