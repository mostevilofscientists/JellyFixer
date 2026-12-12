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
    // Marks albums whose cover the plugin set.
    private const string CoverMarker = "MetadataFixerCover";

    private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp" };

    /// <summary>
    /// For an album in an "Unreleased" folder: uses an image named "cover" in the album's folder if there is one,
    /// in place. Returns true when the album's cover changed and needs saving.
    /// </summary>
    private static Task<bool> ApplyUnreleasedCoverAsync(MusicAlbum album, IProviderManager providerManager, IMediaEncoder mediaEncoder, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        if (!IsInUnreleasedFolder(album.Path, config.UnreleasedFolderName) || !Directory.Exists(album.Path))
        {
            return Task.FromResult(false);
        }

        var coverFile = Directory.EnumerateFiles(album.Path).FirstOrDefault(f =>
            string.Equals(Path.GetFileNameWithoutExtension(f), "cover", StringComparison.OrdinalIgnoreCase)
            && ImageExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));

        // The cover file is used where it is, so no copy is stored. Albums without one keep the art
        // Jellyfin already shows from the songs; saving an extracted copy per album was dropped to save space.
        if (coverFile is null || string.Equals(album.GetImagePath(ImageType.Primary), coverFile, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(false);
        }

        album.SetImagePath(ImageType.Primary, coverFile);
        album.SetProviderId(CoverMarker, "file");
        ChangeLog.Record(album.Name, album.Path, new[] { $"Cover set to {Path.GetFileName(coverFile)}" });
        return Task.FromResult(true);
    }
}
