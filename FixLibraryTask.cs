using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>
/// Cleans up every music item in the library. Runs automatically at the end of every library scan,
/// and can also be run by hand: Dashboard → Scheduled Tasks → Metadata Fixer → "Fix artists and bogus years" → Run.
/// </summary>
public class FixLibraryTask : IScheduledTask, ILibraryPostScanTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<FixLibraryTask> _logger;

    public FixLibraryTask(ILibraryManager libraryManager, ILogger<FixLibraryTask> logger)
    {
        _libraryManager = libraryManager;
        _logger = logger;
    }

    public string Name => "Fix artists and bogus years";

    public string Key => "MetadataFixerFixLibrary";

    public string Description => "Splits ';' artists, removes year 1 / 1901, and locks music in 'Unreleased' folders to file tags only. Run a library scan afterwards so the new artists appear.";

    public string Category => "Metadata Fixer";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Audio, BaseItemKind.MusicAlbum, BaseItemKind.MusicVideo },
            Recursive = true,
        });

        var seenArtists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = items[i];
            if (Fixer.Fix(item))
            {
                await _libraryManager
                    .UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataEdit, cancellationToken)
                    .ConfigureAwait(false);
            }

            try
            {
                await Fixer.EnsureArtistPagesAsync(item, _libraryManager, seenArtists, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One artist failing to look up online shouldn't stop the rest of the library.
                _logger.LogError(ex, "Metadata Fixer couldn't create artist pages for {Name}", item.Name);
            }

            progress.Report(100.0 * (i + 1) / items.Count);
        }
    }

    // Jellyfin calls this after every library scan.
    public Task Run(IProgress<double> progress, CancellationToken cancellationToken) => ExecuteAsync(progress, cancellationToken);

    // No timed schedule: library scans and the watcher already trigger it.
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();
}
