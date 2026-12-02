using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>
/// One-time cleanup of everything already in the library.
/// Dashboard → Scheduled Tasks → Metadata Fixer → "Fix artists and bogus years" → Run.
/// </summary>
public class FixLibraryTask : IScheduledTask
{
    private readonly ILibraryManager _libraryManager;

    public FixLibraryTask(ILibraryManager libraryManager) => _libraryManager = libraryManager;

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

            progress.Report(100.0 * (i + 1) / items.Count);
        }
    }

    // No automatic schedule: the watcher handles new items; run this manually once.
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();
}
