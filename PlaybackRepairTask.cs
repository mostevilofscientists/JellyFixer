using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>
/// The most common cause of Jellyfin playback trouble on every client is a file Jellyfin never finished reading
/// (ffprobe failed or was interrupted during a scan). Without that media info the server doesn't know the length,
/// codecs or bitrate, so players show no seek bar, refuse to play, stop early or transcode for no reason.
/// This re-reads every such file, and fixes the server transcoding settings behind black-screen movie / TV playback
/// (see <see cref="PlaybackSettings"/>). Runs at startup, after each library scan, or by hand from Scheduled Tasks.
/// </summary>
public class PlaybackRepairTask : IScheduledTask, ILibraryPostScanTask
{
    // shortcut: remembered only until the server restarts, so an unreadable file is retried once per restart; persist it if logs get noisy.
    private static readonly ConcurrentDictionary<Guid, byte> Attempted = new();

    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly IServerConfigurationManager _configurationManager;
    private readonly ILogger<PlaybackRepairTask> _logger;

    public PlaybackRepairTask(ILibraryManager libraryManager, IProviderManager providerManager, IFileSystem fileSystem, IServerConfigurationManager configurationManager, ILogger<PlaybackRepairTask> logger)
    {
        _configurationManager = configurationManager;
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    public string Name => "Repair media that won't play properly";

    public string Key => "JellyFixerPlaybackRepair";

    public string Description => "Fixes black screens in movies and TV: switches to software transcoding if the GPU keeps failing, turns on HDR tone mapping, turns off throttling and segment deletion, and re-reads files whose length or format info is missing.";

    public string Category => "JellyFixer";

    public Task Run(IProgress<double> progress, CancellationToken cancellationToken) => ExecuteAsync(progress, cancellationToken);

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        PlaybackSettings.Apply(_configurationManager, _logger);

        var broken = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Audio, BaseItemKind.Movie, BaseItemKind.Episode, BaseItemKind.MusicVideo, BaseItemKind.Video },
                IsVirtualItem = false,
                Recursive = true,
            })
            .Where(NeedsRepair)
            .ToList();

        for (var i = 0; i < broken.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = broken[i];
            Attempted.TryAdd(item.Id, 0);

            // Low priority queue: Jellyfin re-reads them in the background without slowing down anyone watching.
            _providerManager.QueueRefresh(
                item.Id,
                new MetadataRefreshOptions(new DirectoryService(_fileSystem))
                {
                    MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                    ImageRefreshMode = MetadataRefreshMode.ValidationOnly,
                },
                RefreshPriority.Low);

            progress.Report(100.0 * (i + 1) / broken.Count);
        }

        if (broken.Count > 0)
        {
            _logger.LogInformation("JellyFixer queued {Count} files with missing media info to be re-read: {Names}", broken.Count, string.Join(", ", broken.Take(20).Select(b => b.Path)));
        }

        progress.Report(100);
        return Task.CompletedTask;
    }

    // At startup, so transcode failures from the last session are caught; it also runs after every library scan.
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[] { new TaskTriggerInfo { Type = TaskTriggerInfoType.StartupTrigger } };

    private static bool NeedsRepair(BaseItem item)
        => (item.RunTimeTicks ?? 0) <= 0                       // length unknown: no seek bar, early stops
           && !item.IsShortcut && item.IsFileProtocol           // .strm / web links have no file to read
           && File.Exists(item.Path)                           // missing files can't be fixed, only removed by a scan
           && !Attempted.ContainsKey(item.Id);                 // tried already and the file is unreadable
}
