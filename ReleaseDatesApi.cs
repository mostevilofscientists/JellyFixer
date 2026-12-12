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

/// <summary>MusicBrainz requests and the saved release-dates.json.</summary>
internal static partial class ReleaseDates
{
    /// <summary>Albums without MusicBrainz ids: only an exact title match by the same artist counts, so a wrong album is never picked.</summary>
    private static async Task<string> SearchAsync(MusicAlbum album, CancellationToken cancellationToken)
    {
        var artist = album.AlbumArtists.FirstOrDefault() ?? album.Artists.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(album.Name) || string.IsNullOrWhiteSpace(artist))
        {
            return string.Empty;
        }

        var query = $"releasegroup:\"{Escape(album.Name)}\" AND artist:\"{Escape(artist)}\"";
        var json = await GetAsync($"release-group?query={Uri.EscapeDataString(query)}&limit=5&fmt=json", cancellationToken).ConfigureAwait(false);
        if (json is not { } root || !root.TryGetProperty("release-groups", out var groups))
        {
            return string.Empty;
        }

        foreach (var group in groups.EnumerateArray())
        {
            var score = group.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : 0;
            var title = group.TryGetProperty("title", out var t) ? t.GetString() : null;
            if (score >= 95 && string.Equals(title?.Trim(), album.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return FirstReleaseDate(group);
            }
        }

        return string.Empty;
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static string FirstReleaseDate(JsonElement? group)
        => group is { } g && g.TryGetProperty("first-release-date", out var d) ? d.GetString() ?? string.Empty : string.Empty;

    /// <summary>GET from the MusicBrainz API, at most one request a second as MusicBrainz requires. Null on 404.</summary>
    private static async Task<JsonElement?> GetAsync(string path, CancellationToken cancellationToken)
    {
        await RateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var wait = _nextRequest - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }

            using var response = await Http.GetAsync(path, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return doc.RootElement.Clone();
        }
        finally
        {
            _nextRequest = DateTime.UtcNow.AddSeconds(1.1);
            RateGate.Release();
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { BaseAddress = new Uri("https://musicbrainz.org/ws/2/"), Timeout = TimeSpan.FromSeconds(20) };
        // MusicBrainz blocks requests without an identifying User-Agent.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("JellyFixer/1.0 (+https://github.com/mostevilofscientists/JellyFixer)");
        return client;
    }

    private static Dictionary<Guid, string> Load()
    {
        if (_dates is not null)
        {
            return _dates;
        }

        try
        {
            if (FilePath is { } file && File.Exists(file))
            {
                _dates = JsonSerializer.Deserialize<Dictionary<Guid, string>>(File.ReadAllText(file));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken file just means albums get looked up again.
        }

        return _dates ??= new Dictionary<Guid, string>();
    }

    private static void Save()
    {
        try
        {
            if (FilePath is not { } file)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(_dates));
            File.Move(file + ".tmp", file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Kept in memory; written again after the next lookup.
        }
    }
}
