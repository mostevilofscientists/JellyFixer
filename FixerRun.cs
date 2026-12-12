using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>Runs the fixes over many items and creates missing artist pages.</summary>
public static partial class Fixer
{
    // Only one plugin save at a time. Scans fire many events at once, and piling up overlapping writes
    // made the database busy enough that other writes, like tapping the favorite heart, could fail.
    internal static readonly SemaphoreSlim SaveGate = new(1, 1);

    /// <summary>Fixes and saves each item, then makes sure all their artists have pages.</summary>
    public static async Task FixAllAsync(IReadOnlyList<BaseItem> items, ILibraryManager libraryManager, IProviderManager providerManager, IMediaEncoder mediaEncoder, ILogger logger, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var seenArtists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unreleasedFolder = (Plugin.Instance?.Configuration ?? new PluginConfiguration()).UnreleasedFolderName;

        // Look up original release dates first, so tracks fixed before their album still get the date.
        foreach (var album in items.OfType<MusicAlbum>().Where(a => !IsInUnreleasedFolder(a.Path, unreleasedFolder)))
        {
            await ReleaseDates.LookupAsync(album, logger, cancellationToken).ConfigureAwait(false);
        }

        for (var i = 0; i < items.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = items[i];
            await SaveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var changed = Fix(item);
                if (item is MusicAlbum album)
                {
                    try
                    {
                        changed |= await ApplyUnreleasedCoverAsync(album, providerManager, mediaEncoder, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogError(ex, "Metadata Fixer couldn't set the cover for {Name}", item.Name);
                    }
                }

                if (changed)
                {
                    await libraryManager
                        .UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataEdit | ItemUpdateType.ImageUpdate, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            finally
            {
                SaveGate.Release();
            }

            try
            {
                await EnsureArtistPagesAsync(item, libraryManager, seenArtists, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One artist failing to look up online shouldn't stop the rest of the library.
                logger.LogError(ex, "Metadata Fixer couldn't create artist pages for {Name}", item.Name);
            }

            progress?.Report(100.0 * (i + 1) / items.Count);
        }
    }

    /// <summary>
    /// Gives every artist named on a music item its own artist page, so artists that only exist
    /// because a "A; B" tag was split (or only appear as a featured artist) aren't left without one.
    /// <paramref name="seen"/> skips names already handled in this run.
    /// </summary>
    public static Task EnsureArtistPagesAsync(BaseItem item, ILibraryManager libraryManager, ISet<string> seen, CancellationToken cancellationToken)
    {
        var names = ((item as IHasArtist)?.Artists ?? Array.Empty<string>())
            .Concat((item as IHasAlbumArtist)?.AlbumArtists ?? Array.Empty<string>());

        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
            {
                continue;
            }

            // GetArtist creates the artist page when it doesn't exist yet. No photo/bio download here, to save space.
            libraryManager.GetArtist(name);
        }

        return Task.CompletedTask;
    }
}
