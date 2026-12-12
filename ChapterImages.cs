using System;
using System.IO;
using System.Linq;
using System.Threading;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>Turns off chapter image extraction and deletes the existing chapter thumbnails. Chapter markers stay.</summary>
internal static class ChapterImages
{
    public static long Remove(ILibraryManager libraryManager, IChapterManager chapterManager, ILogger logger, CancellationToken cancellationToken)
    {
        foreach (var library in libraryManager.RootFolder.Children.OfType<CollectionFolder>())
        {
            var options = library.GetLibraryOptions();
            if (options.EnableChapterImageExtraction || options.ExtractChapterImagesDuringLibraryScan)
            {
                options.EnableChapterImageExtraction = false;
                options.ExtractChapterImagesDuringLibraryScan = false;
                library.UpdateLibraryOptions(options);
                logger.LogInformation("JellyFixer turned off chapter images for library {Library}", library.Name);
                ChangeLog.Record(library.Name, library.Path, new[] { "Turned off chapter image extraction for this library" });
            }
        }

        long freed = 0;
        foreach (var item in libraryManager.GetItemList(new InternalItemsQuery { HasChapterImages = true, Recursive = true }))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chapters = chapterManager.GetChapters(item.Id);
            var deleted = 0;
            foreach (var chapter in chapters.Where(c => !string.IsNullOrEmpty(c.ImagePath)))
            {
                try
                {
                    var file = new FileInfo(chapter.ImagePath!);
                    if (file.Exists)
                    {
                        freed += file.Length;
                        file.Delete();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue; // keep the reference so the file isn't orphaned
                }

                chapter.ImagePath = null!;
                chapter.ImageTag = null!;
                chapter.ImageDateModified = default;
                deleted++;
            }

            if (deleted > 0)
            {
                ChangeLog.Record(item.Name, item.Path, new[] { $"Deleted {deleted} chapter images (chapter markers kept)" });
            }

            chapterManager.SaveChapters(item, chapters);
        }

        return freed;
    }
}
