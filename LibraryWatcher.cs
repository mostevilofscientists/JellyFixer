using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Events;
using MediaBrowser.Controller;
using MediaBrowser.Controller.BaseItemManager;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>Registers the watcher and the unreleased-music online check with Jellyfin at startup.</summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddHostedService<LibraryWatcher>();
        // Plugins register after Jellyfin's own services, so this replaces the built-in one.
        serviceCollection.AddSingleton<IBaseItemManager, UnreleasedOnlineGate>();
    }
}

/// <summary>
/// Fixes every music item right after Jellyfin adds or updates it, so a metadata
/// refresh or provider that writes "1" / "1901" or "A; B" back gets undone immediately.
/// </summary>
public sealed class LibraryWatcher : IHostedService
{
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly ILogger<LibraryWatcher> _logger;

    public LibraryWatcher(ILibraryManager libraryManager, IProviderManager providerManager, IMediaEncoder mediaEncoder, ILogger<LibraryWatcher> logger)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _mediaEncoder = mediaEncoder;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemChanged;
        _libraryManager.ItemUpdated += OnItemChanged;
        _providerManager.RefreshCompleted += OnRefreshCompleted;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemChanged;
        _libraryManager.ItemUpdated -= OnItemChanged;
        _providerManager.RefreshCompleted -= OnRefreshCompleted;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Scanning one library (or refreshing any folder) runs through Jellyfin's refresh queue, not the
    /// "Scan All Libraries" post-scan step, so this runs the full fix on everything inside it when it finishes.
    /// </summary>
    private async void OnRefreshCompleted(object? sender, GenericEventArgs<BaseItem> e)
    {
        try
        {
            var items = new List<BaseItem> { e.Argument };
            if (e.Argument is Folder folder)
            {
                items.AddRange(folder.GetRecursiveChildren(i => i is Audio or MusicAlbum or MusicVideo));
            }

            await Fixer.FixAllAsync(items, _libraryManager, _providerManager, _mediaEncoder, _logger, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Metadata Fixer failed after refreshing {Name}", e.Argument?.Name);
        }
    }

    private async void OnItemChanged(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            // Fix() returns false once the item is clean, so our own save can't loop.
            await Fixer.SaveGate.WaitAsync().ConfigureAwait(false);
            bool changed;
            try
            {
                changed = Fixer.Fix(e.Item);
                if (changed)
                {
                    await _libraryManager
                        .UpdateItemAsync(e.Item, e.Item.GetParent(), ItemUpdateType.MetadataEdit, CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
            finally
            {
                Fixer.SaveGate.Release();
            }

            if (changed)
            {
                _logger.LogInformation("Metadata Fixer cleaned {Name}", e.Item.Name);

                // A split can name artists the server has never seen; give them pages right away.
                await Fixer.EnsureArtistPagesAsync(e.Item, _libraryManager, new HashSet<string>(StringComparer.OrdinalIgnoreCase), CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Metadata Fixer failed on {Name}", e.Item?.Name);
        }
    }
}
