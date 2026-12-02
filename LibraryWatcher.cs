using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFixer;

/// <summary>Registers the watcher with Jellyfin at startup.</summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
        => serviceCollection.AddHostedService<LibraryWatcher>();
}

/// <summary>
/// Fixes every music item right after Jellyfin adds or updates it, so a metadata
/// refresh or provider that writes "1" / "1901" or "A; B" back gets undone immediately.
/// </summary>
public sealed class LibraryWatcher : IHostedService
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<LibraryWatcher> _logger;

    public LibraryWatcher(ILibraryManager libraryManager, ILogger<LibraryWatcher> logger)
    {
        _libraryManager = libraryManager;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemChanged;
        _libraryManager.ItemUpdated += OnItemChanged;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemChanged;
        _libraryManager.ItemUpdated -= OnItemChanged;
        return Task.CompletedTask;
    }

    private async void OnItemChanged(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            // Fix() returns false once the item is clean, so our own save can't loop.
            if (Fixer.Fix(e.Item))
            {
                await _libraryManager
                    .UpdateItemAsync(e.Item, e.Item.GetParent(), ItemUpdateType.MetadataEdit, CancellationToken.None)
                    .ConfigureAwait(false);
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
