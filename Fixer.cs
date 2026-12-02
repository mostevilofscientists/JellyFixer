using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>The actual fixes. Returns true when the item was changed and needs saving.</summary>
public static class Fixer
{
    /// <summary>
    /// Gives every artist named on a music item its own artist page, so artists that only exist
    /// because a "A; B" tag was split (or only appear as a featured artist) aren't left without one.
    /// <paramref name="seen"/> skips names already handled in this run.
    /// </summary>
    public static async Task EnsureArtistPagesAsync(BaseItem item, ILibraryManager libraryManager, ISet<string> seen, CancellationToken cancellationToken)
    {
        var names = ((item as IHasArtist)?.Artists ?? Array.Empty<string>())
            .Concat((item as IHasAlbumArtist)?.AlbumArtists ?? Array.Empty<string>());

        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
            {
                continue;
            }

            // GetArtist creates the artist page when it doesn't exist yet.
            var artist = libraryManager.GetArtist(name);
            if (artist.DateLastRefreshed == default)
            {
                // Brand-new page: fetch its photo and bio now instead of waiting for the next scan.
                await artist.RefreshMetadata(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static bool Fix(BaseItem item)
    {
        // Only touch music, so real 1901 films in movie libraries are left alone.
        if (item is not (Audio or MusicAlbum or MusicVideo))
        {
            return false;
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var delimiters = config.ArtistDelimiters.ToCharArray();
        var changed = false;

        // Unreleased music: lock the item. Jellyfin then skips every online provider for it,
        // but still reads the file's own tags (its tag reader is a "forced" provider that runs on locked items).
        // We only ever lock, never unlock, so anything you lock by hand stays locked.
        var unreleased = IsInUnreleasedFolder(item.Path, config.UnreleasedFolderName);
        if (!item.IsLocked && unreleased)
        {
            item.IsLocked = true;
            changed = true;
        }

        if (item is IHasArtist hasArtist && TrySplit(hasArtist.Artists, delimiters, out var artists))
        {
            hasArtist.Artists = artists;
            changed = true;
        }

        if (item is IHasAlbumArtist hasAlbumArtist && TrySplit(hasAlbumArtist.AlbumArtists, delimiters, out var albumArtists))
        {
            hasAlbumArtist.AlbumArtists = albumArtists;
            changed = true;
        }

        // Unreleased music has no real release year, so every year is cleared there, not just the bogus ones.
        if (item.ProductionYear is int year && (unreleased || config.BogusYears.Contains(year)))
        {
            item.ProductionYear = null;
            changed = true;
        }

        if (item.PremiereDate is DateTime date && (unreleased || config.BogusYears.Contains(date.Year)))
        {
            item.PremiereDate = null;
            changed = true;
        }

        return changed;
    }

    private static bool IsInUnreleasedFolder(string? path, string folderName)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folderName))
        {
            return false;
        }

        return path
            .Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
            // Any folder whose name contains the word counts, e.g. "Unreleased Songs" or "Artist - Unreleased".
            .Any(segment => segment.Contains(folderName, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TrySplit(IReadOnlyList<string>? names, char[] delimiters, out string[] result)
    {
        result = Array.Empty<string>();
        if (names is null || delimiters.Length == 0 || !names.Any(n => n.IndexOfAny(delimiters) >= 0))
        {
            return false;
        }

        result = names
            .SelectMany(n => n.Split(delimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return true;
    }
}
