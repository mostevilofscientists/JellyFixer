using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>
/// Fixes the server transcoding settings behind most "black screen" movie and TV playback:
/// a hardware encoder that can't start, HDR without tone mapping, and throttling / segment deletion
/// that leave a player waiting on video that was never made or was already deleted.
/// </summary>
internal static class PlaybackSettings
{
    // Lines ffmpeg writes when the GPU encoder/decoder can't be used. One failed transcode = black screen.
    private static readonly string[] HardwareFailures =
    {
        "Failed to initialise VAAPI", "No VA display found", "vaInitialize failed", "Device creation failed",
        "Failed to create a VAAPI device", "Error creating a MFX session", "Error initializing an internal MFX session",
        "Cannot load libcuda", "Cannot load libnvcuvid", "CUDA_ERROR", "OpenEncodeSessionEx failed", "No capable devices found",
        "Failed to create Direct3D device", "AMF failed", "Failed to open VideoToolbox", "Error while opening encoder",
        "Failed to upload frame", "Cannot allocate memory for hardware frames",
    };

    public static void Apply(IConfigurationManager configurationManager, ILogger logger)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return;
        }

        var options = configurationManager.GetEncodingOptions();
        var notes = new List<string>();

        // One-time defaults, so a setting you change back by hand afterwards is left alone.
        if (!plugin.Configuration.PlaybackSettingsApplied)
        {
            if (options.EnableThrottling)
            {
                options.EnableThrottling = false;
                notes.Add("Turned off transcode throttling (players could stall on a black screen after pausing or seeking)");
            }

            if (options.EnableSegmentDeletion)
            {
                options.EnableSegmentDeletion = false;
                notes.Add("Turned off segment deletion (seeking back could hit deleted video and go black)");
            }

            if (!options.EnableTonemapping)
            {
                options.EnableTonemapping = true;
                notes.Add("Turned on tone mapping (HDR / Dolby Vision movies transcoded without it play black or washed out)");
            }

            if (options.MaxMuxingQueueSize < 2048)
            {
                notes.Add($"Raised max muxing queue size {options.MaxMuxingQueueSize} → 2048 (stops \"Too many packets buffered\" transcode failures)");
                options.MaxMuxingQueueSize = 2048;
            }

            plugin.Configuration.PlaybackSettingsApplied = true;
        }

        // Checked on every run: if recent transcodes failed because the hardware encoder can't start, use the CPU instead.
        // Only the last week counts, so old failures from a GPU fixed long ago don't switch it off.
        var since = new[] { plugin.Configuration.LastTranscodeLogCheck, DateTime.UtcNow.AddDays(-7) }.Max();
        plugin.Configuration.LastTranscodeLogCheck = DateTime.UtcNow;
        if (options.HardwareAccelerationType != HardwareAccelerationType.none)
        {
            var failed = CountHardwareFailures(configurationManager.CommonApplicationPaths.LogDirectoryPath, since, logger);
            if (failed >= 2)
            {
                notes.Add($"Switched hardware acceleration {options.HardwareAccelerationType} → none (software): {failed} recent transcodes failed because the GPU couldn't start. Turn it back on in Dashboard → Playback → Transcoding once the GPU works in Jellyfin.");
                options.HardwareAccelerationType = HardwareAccelerationType.none;
            }
        }

        plugin.SaveConfiguration();
        if (notes.Count == 0)
        {
            return;
        }

        configurationManager.SaveConfiguration("encoding", options);
        ChangeLog.Record("Server playback settings", null, notes);
        logger.LogInformation("JellyFixer changed playback settings: {Changes}", string.Join("; ", notes));
    }

    /// <summary>Hardware transcodes since <paramref name="since"/> whose ffmpeg log shows the GPU failing.</summary>
    internal static int CountHardwareFailures(string logDirectory, DateTime since, ILogger logger)
    {
        try
        {
            return new DirectoryInfo(logDirectory)
                .EnumerateFiles("FFmpeg.*.log")
                .Where(f => f.LastWriteTimeUtc > since)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(30)
                .Count(f => IsHardwareFailure(File.ReadAllText(f.FullName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "JellyFixer couldn't read the transcode logs in {Dir}", logDirectory);
            return 0;
        }
    }

    internal static bool IsHardwareFailure(string log)
        => (log.Contains("-init_hw_device", StringComparison.Ordinal) || log.Contains("-hwaccel", StringComparison.Ordinal))
           && HardwareFailures.Any(f => log.Contains(f, StringComparison.OrdinalIgnoreCase));
}
