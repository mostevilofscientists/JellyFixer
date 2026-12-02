using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>Album covers for unreleased music.</summary>
public static partial class Fixer
{
    // Remembers where an album's cover came from, so embedded art is only extracted once.
    private const string CoverMarker = "MetadataFixerCover";

    private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp" };

    /// <summary>
    /// For an album in an "Unreleased" folder: uses an image named "cover" in the album's folder if there is one,
    /// otherwise the art embedded in its songs. Returns true when the album's cover changed and needs saving.
    /// </summary>
    private static async Task<bool> ApplyUnreleasedCoverAsync(MusicAlbum album, IProviderManager providerManager, IMediaEncoder mediaEncoder, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        if (!IsInUnreleasedFolder(album.Path, config.UnreleasedFolderName) || !Directory.Exists(album.Path))
        {
            return false;
        }

        var coverFile = Directory.EnumerateFiles(album.Path).FirstOrDefault(f =>
            string.Equals(Path.GetFileNameWithoutExtension(f), "cover", StringComparison.OrdinalIgnoreCase)
            && ImageExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));

        if (coverFile is not null)
        {
            if (string.Equals(album.GetImagePath(ImageType.Primary), coverFile, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            album.SetImagePath(ImageType.Primary, coverFile);
            album.SetProviderId(CoverMarker, "file");
            return true;
        }

        if (album.GetProviderId(CoverMarker) == "embedded")
        {
            return false;
        }

        foreach (var track in album.Tracks.OrderBy(t => t.ParentIndexNumber).ThenBy(t => t.IndexNumber))
        {
            string? extracted;
            try
            {
                extracted = await mediaEncoder.ExtractAudioImage(track.Path, null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                continue; // this song has no embedded art; try the next one
            }

            if (string.IsNullOrEmpty(extracted) || !File.Exists(extracted))
            {
                continue;
            }

            await providerManager.SaveImage(album, extracted, "image/jpeg", ImageType.Primary, null, false, cancellationToken).ConfigureAwait(false);
            album.SetProviderId(CoverMarker, "embedded");
            return true;
        }

        return false;
    }
}
