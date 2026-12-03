using System;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>Settings (editable in the plugin's XML config file).</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Each character here splits an artist tag, e.g. "Artist A; Artist B".</summary>
    public string ArtistDelimiters { get; set; } = ";";

    /// <summary>Years treated as "no year" and wiped from music items.</summary>
    public int[] BogusYears { get; set; } = { 1, 1901 };

    /// <summary>
    /// Music inside a folder with this name (anywhere in its path) is "unreleased":
    /// Jellyfin reads only the audio files' own tags and never asks online providers.
    /// Everything else is "released" and uses the normal providers. Empty = off.
    /// </summary>
    public string UnreleasedFolderName { get; set; } = "Unreleased";
}

public class Plugin : BasePlugin<PluginConfiguration>
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "JellyFixer";

    public override string Description => "Splits \"A; B\" artists into separate artists, removes bogus years (1, 1901), clears all years and dates in \"Unreleased\" folders, uses cover images or embedded song art for unreleased albums, and creates pages for new artists. Runs on every library scan.";

    public override Guid Id => Guid.Parse("6f3b2c9e-4a1d-4e8b-9c7a-2d5e8f1a0b37");
}
