using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>
/// Original release dates for released albums, from MusicBrainz's release group ("first-release-date"),
/// so a remaster or reissue doesn't show its reissue year. Saved to release-dates.json in the plugin's data
/// folder, so each album is looked up once and the date is put back whenever a refresh rewrites it from tags.
/// </summary>
internal static partial class ReleaseDates
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim RateGate = new(1, 1);
    private static readonly object Gate = new();
    private static DateTime _nextRequest = DateTime.MinValue;

    // Album id → "yyyy", "yyyy-MM" or "yyyy-MM-dd"; "" means MusicBrainz has no date, so don't ask again.
    private static Dictionary<Guid, string>? _dates;

    private static string? FilePath => Plugin.Instance is { } plugin ? Path.Combine(plugin.DataFolderPath, "release-dates.json") : null;

    public static bool TryGet(Guid albumId, out string date)
    {
        lock (Gate)
        {
            return Load().TryGetValue(albumId, out date!) && date.Length > 0;
        }
    }

    /// <summary>Looks the album up on MusicBrainz unless it already has been. Network errors leave it for the next scan.</summary>
    public static async Task LookupAsync(MusicAlbum album, ILogger logger, CancellationToken cancellationToken)
    {
        lock (Gate)
        {
            if (Load().ContainsKey(album.Id))
            {
                return;
            }
        }

        string date;
        try
        {
            var releaseGroup = album.GetProviderId(MetadataProvider.MusicBrainzReleaseGroup);
            var release = album.GetProviderId(MetadataProvider.MusicBrainzAlbum);
            if (!string.IsNullOrWhiteSpace(releaseGroup))
            {
                date = FirstReleaseDate(await GetAsync($"release-group/{Uri.EscapeDataString(releaseGroup)}?fmt=json", cancellationToken).ConfigureAwait(false));
            }
            else if (!string.IsNullOrWhiteSpace(release))
            {
                var json = await GetAsync($"release/{Uri.EscapeDataString(release)}?inc=release-groups&fmt=json", cancellationToken).ConfigureAwait(false);
                date = json is { } r && r.TryGetProperty("release-group", out var group) ? FirstReleaseDate(group) : string.Empty;
            }
            else
            {
                date = await SearchAsync(album, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LogDebug(ex, "JellyFixer couldn't look up the release date of {Name}", album.Name);
            return;
        }

        lock (Gate)
        {
            Load()[album.Id] = date;
            Save();
        }
    }

    /// <summary>Sets the item's year and release date to <paramref name="date"/>. True when something changed.</summary>
    public static bool Apply(BaseItem item, string date, List<string> notes)
    {
        if (date.Length < 4 || !int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            return false;
        }

        var changed = false;
        if (item.ProductionYear != year)
        {
            notes.Add($"Year {item.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "none"} → {year} (original release)");
            item.ProductionYear = year;
            changed = true;
        }

        // A full date is used as is; with only a year (or year-month), keep the existing date if it's in that year.
        DateTime? wanted = DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var full)
            ? full
            : item.PremiereDate?.Year == year ? item.PremiereDate : null;
        if (item.PremiereDate?.Date != wanted?.Date)
        {
            notes.Add($"Release date {item.PremiereDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "none"} → {wanted?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "none"} (original release)");
            item.PremiereDate = wanted;
            changed = true;
        }

        return changed;
    }
}
