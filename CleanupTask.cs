using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>
/// Frees disk space by deleting files Jellyfin rebuilds on demand: leftover transcodes, temp files, and cached
/// images/subtitles nobody has used lately, plus all chapter thumbnails (chapter image extraction is switched off). Jellyfin's own cleanup waits 30 days; this one is much tighter.
/// Never touches media or other metadata; the only setting changed is chapter image extraction. Runs after every library scan.
/// </summary>
public class CleanupTask : IScheduledTask, ILibraryPostScanTask
{
    private readonly IServerConfigurationManager _config;
    private readonly ILibraryManager _libraryManager;
    private readonly IChapterManager _chapterManager;
    private readonly ILogger<CleanupTask> _logger;

    public CleanupTask(IServerConfigurationManager config, ILibraryManager libraryManager, IChapterManager chapterManager, ILogger<CleanupTask> logger)
    {
        _config = config;
        _libraryManager = libraryManager;
        _chapterManager = chapterManager;
        _logger = logger;
    }

    public string Name => "Free up storage";

    public string Key => "JellyFixerCleanup";

    public string Description => "Deletes leftover transcodes and temp files older than a day, and cached images/subtitles unused for a week (all rebuilt when needed). Also turns off chapter images and deletes existing ones; chapter markers stay.";

    public string Category => "JellyFixer";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var paths = _config.ApplicationPaths;
        long freed = 0;
        // A live transcode is written every few seconds, so anything a day old is abandoned.
        var transcodes = _config.GetTranscodePath();
        // Only a real transcode folder: never sweep a custom path that points somewhere shared like a media drive.
        if (transcodes.Contains("transcod", StringComparison.OrdinalIgnoreCase))
        {
            freed += Sweep(transcodes, TimeSpan.FromDays(1), cancellationToken);
        }

        freed += Sweep(paths.TempDirectory, TimeSpan.FromDays(1), cancellationToken);
        progress.Report(50);
        freed += Sweep(paths.CachePath, TimeSpan.FromDays(7), cancellationToken);
        freed += ChapterImages.Remove(_libraryManager, _chapterManager, _logger, cancellationToken);
        progress.Report(100);
        _logger.LogInformation("JellyFixer freed {MegaBytes:N1} MB", freed / 1048576.0);
        if (freed > 0)
        {
            ChangeLog.Record("Storage cleanup", null, new[] { $"Freed {freed / 1048576.0:N1} MB of old transcodes, temp files, cache and chapter images" });
        }
        return Task.CompletedTask;
    }

    public Task Run(IProgress<double> progress, CancellationToken cancellationToken) => ExecuteAsync(progress, cancellationToken);

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();

    /// <summary>Deletes files not written or read within maxAge. Folders are kept, Jellyfin expects them. Returns bytes freed.</summary>
    internal static long Sweep(string? root, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return 0;
        }

        var cutoff = DateTime.UtcNow - maxAge;
        long freed = 0;
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (file.LastWriteTimeUtc > cutoff || file.LastAccessTimeUtc > cutoff)
                {
                    continue;
                }

                var size = file.Length;
                file.Delete();
                freed += size;
            }
            catch (IOException)
            {
                // In use right now: leave it for next time.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return freed;
    }
}
