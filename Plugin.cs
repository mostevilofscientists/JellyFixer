using System;
using System.Collections.Generic;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>Settings (editable in the plugin's XML config file).</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Each character here splits an artist tag, e.g. "Artist A; Artist B". Kept so older config files still load.</summary>
    public string ArtistDelimiters { get; set; } = ";";

    /// <summary>
    /// Separators between artists in an artist / album artist tag (case ignored). Each one becomes its own artist,
    /// exactly as if the tag had used ";". Spaces matter: " x " won't touch names that merely contain an x.
    /// </summary>
    public string[] ArtistSeparators { get; set; } =
    {
        ";", "&", ",", "//", "/", "\\", "|", " feat. ", " feat ", " ft. ", " ft ", " featuring ", " x ", " vs. ", " vs ",
        " (feat. ", " (ft. ", " (featuring ", " [feat. ", " [ft. ",
    };

    /// <summary>
    /// Real names that contain a separator and must never be split. Add your own to the plugin's XML config file.
    /// </summary>
    public string[] ArtistSplitExceptions { get; set; } =
    {
        "AC/DC", "Earth, Wind & Fire", "Tyler, The Creator", "Simon & Garfunkel", "Hall & Oates", "Daryl Hall & John Oates",
        "Crosby, Stills, Nash & Young", "Crosby, Stills & Nash", "Emerson, Lake & Palmer", "Blood, Sweat & Tears",
        "Peter, Paul and Mary", "Mumford & Sons", "Iron & Wine", "Belle & Sebastian", "Kool & the Gang",
        "Sly & the Family Stone", "Huey Lewis & the News", "Tom Petty & the Heartbreakers", "Bob Marley & the Wailers",
        "Echo & the Bunnymen", "Chase & Status", "Above & Beyond", "Brooks & Dunn", "Sam & Dave", "Ike & Tina Turner",
        "Lil Nas X", "Malcolm X",
    };

    /// <summary>Years treated as "no year" and wiped from music items.</summary>
    public int[] BogusYears { get; set; } = { 1, 1901 };

    /// <summary>
    /// Music inside a folder with this name (anywhere in its path) is "unreleased":
    /// Jellyfin reads the audio files' own tags first and only asks online providers when the files have none.
    /// Everything else is "released" and uses the normal providers. Empty = off.
    /// </summary>
    public string UnreleasedFolderName { get; set; } = "Unreleased";

    /// <summary>True once the one-time black-screen transcoding defaults were applied; later manual changes are kept.</summary>
    public bool PlaybackSettingsApplied { get; set; }

    /// <summary>Transcode logs older than this were already checked for GPU failures.</summary>
    public DateTime LastTranscodeLogCheck { get; set; } = DateTime.MinValue;
}

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "JellyFixer";

    public override string Description => "Splits artists joined by ; & , / feat. x and similar into separate artists, removes bogus years (1, 1901), clears all years and dates in \"Unreleased\" folders, uses cover images for unreleased albums, creates pages for new artists, and frees storage by clearing old transcodes, temp files and unused cache. Runs on every library scan.";

    public override Guid Id => Guid.Parse("6f3b2c9e-4a1d-4e8b-9c7a-2d5e8f1a0b37");

    /// <summary>The changes page: opens from Dashboard → Plugins → JellyFixer, and from the dashboard menu.</summary>
    public IEnumerable<PluginPageInfo> GetPages() => new[]
    {
        new PluginPageInfo
        {
            Name = "JellyFixer",
            DisplayName = "JellyFixer changes",
            EmbeddedResourcePath = GetType().Namespace + ".changes.html",
            EnableInMainMenu = true,
            MenuIcon = "history",
        },
    };
}
