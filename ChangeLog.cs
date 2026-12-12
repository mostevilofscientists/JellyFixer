using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>One change JellyFixer made.</summary>
public record ChangeEntry(DateTime Time, string Item, string? Path, string Change);

/// <summary>Every change JellyFixer makes, newest kept, saved to changes.json in the plugin's data folder.</summary>
internal static class ChangeLog
{
    private const int MaxEntries = 5000;
    private static readonly object Gate = new();
    // Scans make changes in bursts; write the file once things go quiet instead of after every item.
    // shortcut: changes from the last few seconds before a shutdown can be lost, make Flush run on shutdown if that matters.
    private static readonly Timer FlushTimer = new(_ => Flush());
    private static List<ChangeEntry>? _entries;

    private static string? FilePath => Plugin.Instance is { } plugin ? System.IO.Path.Combine(plugin.DataFolderPath, "changes.json") : null;

    public static void Record(string item, string? path, IEnumerable<string> changes)
    {
        lock (Gate)
        {
            var entries = Load();
            entries.AddRange(changes.Select(c => new ChangeEntry(DateTime.UtcNow, item, path, c)));
            if (entries.Count > MaxEntries)
            {
                entries.RemoveRange(0, entries.Count - MaxEntries);
            }
        }

        FlushTimer.Change(5000, Timeout.Infinite);
    }

    /// <summary>Newest first.</summary>
    public static ChangeEntry[] All()
    {
        lock (Gate)
        {
            return Load().AsEnumerable().Reverse().ToArray();
        }
    }

    private static void Flush()
    {
        try
        {
            lock (Gate)
            {
                if (_entries is null || FilePath is not { } file)
                {
                    return;
                }

                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(_entries));
                File.Move(file + ".tmp", file, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Retried on the next change; the list in memory is still complete.
        }
    }

    private static List<ChangeEntry> Load()
    {
        if (_entries is not null)
        {
            return _entries;
        }

        try
        {
            if (FilePath is { } file && File.Exists(file))
            {
                _entries = JsonSerializer.Deserialize<List<ChangeEntry>>(File.ReadAllText(file));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken file just starts a fresh list.
        }

        return _entries ??= new List<ChangeEntry>();
    }
}

/// <summary>Feeds the JellyFixer changes page. Admins only.</summary>
[ApiController]
[Route("JellyFixer")]
[Authorize(Policy = "RequiresElevation")]
public class ChangesController : ControllerBase
{
    [HttpGet("Changes")]
    public ActionResult<ChangeEntry[]> GetChanges() => ChangeLog.All();
}
