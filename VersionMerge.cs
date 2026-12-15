using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>
/// Jellyfin only groups files of one movie as versions when every file name starts with the folder name.
/// This merges all movies sitting in the same movie folder into one, so the extra files show up in the
/// details page's version dropdown instead of as separate movies. Same result as the "Merge versions" button.
/// </summary>
public class VersionMergeTask : ILibraryPostScanTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<VersionMergeTask> _logger;

    public VersionMergeTask(ILibraryManager libraryManager, ILogger<VersionMergeTask> logger)
    {
        _libraryManager = libraryManager;
        _logger = logger;
    }

    public async Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        // Movies loose in a library's root folder are different films, never versions of one.
        var roots = _libraryManager.RootFolder.Children.OfType<CollectionFolder>()
            .SelectMany(l => l.PhysicalLocations)
            .Select(p => Path.TrimEndingDirectorySeparator(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var groups = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Movie },
                IsVirtualItem = false,
                Recursive = true,
            })
            .OfType<Video>()
            .Where(v => v.IsFileProtocol && !string.IsNullOrEmpty(v.Path))
            .GroupBy(v => Path.GetDirectoryName(v.Path) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0 && !roots.Contains(Path.TrimEndingDirectorySeparator(g.Key)))
            .Select(g => g.ToList())
            .Where(NeedsMerge)
            .ToList();

        for (var i = 0; i < groups.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await MergeAsync(groups[i], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "JellyFixer couldn't merge the versions in {Folder}", Path.GetDirectoryName(groups[i][0].Path));
            }

            progress.Report(100.0 * (i + 1) / groups.Count);
        }

        progress.Report(100);
    }

    internal static bool NeedsMerge(IReadOnlyList<Video> movies)
    {
        // More than one movie still shown on its own (already merged ones point at their primary).
        if (movies.Count(m => string.IsNullOrEmpty(m.PrimaryVersionId)) < 2)
        {
            return false;
        }

        // A folder holding several different films (e.g. a "Marvel" collection folder) isn't one movie.
        return movies.Select(m => m.GetProviderId(MetadataProvider.Tmdb))
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct()
            .Count() <= 1;
    }

    private async Task MergeAsync(List<Video> movies, CancellationToken cancellationToken)
    {
        // The full-length, highest-resolution file becomes the main entry; short clips and lower qualities go in the dropdown.
        var primary = movies.FirstOrDefault(m => string.IsNullOrEmpty(m.PrimaryVersionId) && m.LinkedAlternateVersions.Length > 0)
            ?? movies.OrderByDescending(m => m.RunTimeTicks ?? 0)
                .ThenByDescending(m => m.GetDefaultVideoStream()?.Width ?? 0)
                .First();

        var alternates = primary.LinkedAlternateVersions.ToList();
        foreach (var movie in movies.Where(m => !m.Id.Equals(primary.Id)))
        {
            movie.SetPrimaryVersionId(primary.Id.ToString("N"));
            await movie.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);

            if (!alternates.Any(a => string.Equals(a.Path, movie.Path, StringComparison.OrdinalIgnoreCase)))
            {
                alternates.Add(new LinkedChild { Path = movie.Path, ItemId = movie.Id });
            }
        }

        primary.LinkedAlternateVersions = alternates.ToArray();
        await primary.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("JellyFixer merged {Count} files in {Folder} into one movie with versions", movies.Count, Path.GetDirectoryName(primary.Path));
        ChangeLog.Record(primary.Name, primary.Path, new[] { $"Merged {movies.Count - 1} other file(s) in this folder into a version dropdown" });
    }
}
