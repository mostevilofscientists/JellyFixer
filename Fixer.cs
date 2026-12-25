using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>The actual fixes. Returns true when the item was changed and needs saving.</summary>
public static partial class Fixer
{
    private const string UnlockMarker = "MetadataFixerUnlocked";
    private static readonly PluginConfiguration Defaults = new();

    public static bool Fix(BaseItem item)
    {
        // Only touch music, so real 1901 films in movie libraries are left alone.
        if (item is not (Audio or MusicAlbum or MusicVideo))
        {
            return false;
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        // Config files saved by older versions keep their old lists, so the built-in separators (like ",") and
        // exceptions (like "Tyler, The Creator") always apply on top of whatever is saved.
        var separators = config.ArtistSeparators.Concat(Defaults.ArtistSeparators).Concat(config.ArtistDelimiters.Select(c => c.ToString())).ToArray();
        var exceptions = config.ArtistSplitExceptions.Concat(Defaults.ArtistSplitExceptions).ToArray();
        var changed = false;
        var notes = new List<string>();

        // Versions 1.0.0-1.0.6 locked unreleased music, but Jellyfin skips reading a locked song's own tags.
        // Unlock those once; the marker means anything you lock by hand afterwards stays locked.
        var unreleased = IsInUnreleasedFolder(item.Path, config.UnreleasedFolderName);
        if (unreleased && item.IsLocked && item.GetProviderId(UnlockMarker) is null)
        {
            item.IsLocked = false;
            item.SetProviderId(UnlockMarker, "1");
            notes.Add("Unlocked so its own file tags are read");
            changed = true;
        }

        if (item is IHasArtist hasArtist && TrySplit(hasArtist.Artists, separators, exceptions, out var artists))
        {
            notes.Add($"Artists: {string.Join("; ", hasArtist.Artists)} → {string.Join("; ", artists)}");
            hasArtist.Artists = artists;
            changed = true;
        }

        if (item is IHasAlbumArtist hasAlbumArtist && TrySplit(hasAlbumArtist.AlbumArtists, separators, exceptions, out var albumArtists))
        {
            notes.Add($"Album artists: {string.Join("; ", hasAlbumArtist.AlbumArtists)} → {string.Join("; ", albumArtists)}");
            hasAlbumArtist.AlbumArtists = albumArtists;
            changed = true;
        }

        // Unreleased music has no real release year, so every year is cleared there, not just the bogus ones.
        if (item.ProductionYear is int year && (unreleased || config.BogusYears.Contains(year)))
        {
            item.ProductionYear = null;
            notes.Add($"Removed year {year}");
            changed = true;
        }

        if (item.PremiereDate is DateTime date && (unreleased || config.BogusYears.Contains(date.Year)))
        {
            item.PremiereDate = null;
            notes.Add($"Removed release date {date:yyyy-MM-dd}");
            changed = true;
        }

        // Released music gets its original release date (looked up by ReleaseDates), not a reissue's or a tag's.
        var albumId = item is MusicAlbum ? item.Id : (item as Audio)?.AlbumEntity?.Id;
        if (!unreleased && albumId is Guid id && ReleaseDates.TryGet(id, out var original) && ReleaseDates.Apply(item, original, notes))
        {
            changed = true;
        }

        if (changed)
        {
            ChangeLog.Record(item.Name, item.Path, notes);
        }

        return changed;
    }

    internal static bool IsInUnreleasedFolder(string? path, string folderName)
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
}
