using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// Replaces the tile picture Jellyfin cached from an earlier version (card T1). Jellyfin asks
/// <see cref="JellywaveChannel.GetChannelImage"/> only while the channel has no picture (12.4's
/// <c>ChannelImageProvider.HasChanged</c>), so a server keeps the picture it fetched when the channel was created. This
/// check runs at startup (<see cref="TileImageStartupTask"/>): when the channel's Primary picture is a local file whose
/// bytes are the wave v0.1.0.0 to v0.5.0.0 shipped (<see cref="ShippedWaveSha256"/>), it saves the current tile in its
/// place. Any other picture (one an admin set, or the new tile already) stays. It never creates the channel: a server
/// without one gets the current tile from <see cref="JellywaveChannel.GetChannelImage"/> when Jellyfin creates it.
/// </summary>
public sealed class TileImageRefresh
{
    /// <summary>
    /// The SHA-256 of the tile picture v0.1.0.0 to v0.5.0.0 shipped (the SUB/WAVE wave, <c>Assets/logo.png</c> until
    /// card T1). Pinned by a test against a copy of that file, so a new <c>logo.png</c> cannot move it.
    /// </summary>
    public const string ShippedWaveSha256 = "82ae2108cb70a2709dcd4a23c4f83957b887e0a4fc9c65779abccab5bb457d73";

    /// <summary>The length of that file in bytes: any other length is not the wave, so it is not hashed.</summary>
    public const long ShippedWaveLength = 30_831;

    private readonly Func<ChannelResolution> _resolve;
    private readonly Func<BaseItem, Stream, string, CancellationToken, Task> _saveImage;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<TileImageRefresh> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TileImageRefresh"/> class. DI resolves this constructor.
    /// </summary>
    /// <param name="finder">Finds the channel entity without creating it.</param>
    /// <param name="providerManager">The provider manager that saves item images.</param>
    /// <param name="libraryManager">The library manager that persists the channel.</param>
    /// <param name="logger">The logger.</param>
    public TileImageRefresh(LiveItemFinder finder, IProviderManager providerManager, ILibraryManager libraryManager, ILogger<TileImageRefresh> logger)
        : this(() => finder.Resolve(Plugin.Instance?.Configuration), (item, stream, mime, ct) => providerManager.SaveImage(item, stream, mime, ImageType.Primary, null, ct), libraryManager, logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TileImageRefresh"/> class with an explicit resolver and image saver (tests).
    /// </summary>
    /// <param name="resolve">Resolves the channel entity.</param>
    /// <param name="saveImage">Saves a stream as the item's Primary image.</param>
    /// <param name="libraryManager">The library manager that persists the channel.</param>
    /// <param name="logger">The logger.</param>
    internal TileImageRefresh(Func<ChannelResolution> resolve, Func<BaseItem, Stream, string, CancellationToken, Task> saveImage, ILibraryManager libraryManager, ILogger<TileImageRefresh> logger)
    {
        _resolve = resolve;
        _saveImage = saveImage;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>
    /// Replaces the channel's picture when it is the shipped wave.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token; checked before the save, not during it.</param>
    /// <returns>True when the picture was replaced.</returns>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        var channel = _resolve().Channel;
        if (channel is null)
        {
            _logger.LogDebug("Tile picture check: no channel entity yet, or its name collides; nothing to replace");
            return false;
        }

        var image = channel.GetImageInfo(ImageType.Primary, 0);
        if (image is null || !image.IsLocalFile || !File.Exists(image.Path))
        {
            _logger.LogDebug("Tile picture check: the tile has no local picture; Jellyfin fetches the current one itself");
            return false;
        }

        string? hash = null;
        var file = File.OpenRead(image.Path);
        await using (file.ConfigureAwait(false))
        {
            if (file.Length == ShippedWaveLength)
            {
                hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false));
            }
        }

        if (!string.Equals(hash, ShippedWaveSha256, StringComparison.Ordinal))
        {
            _logger.LogDebug("Tile picture check: the tile's picture is not the old wave; it stays");
            return false;
        }

        var tile = JellywaveChannel.OpenTileStream();
        if (tile is null)
        {
            _logger.LogError("Embedded tile resource is missing from the assembly; the tile keeps its old picture");
            return false;
        }

        // CancellationToken.None on purpose, as in StationLogos.ApplyAsync: ImageSaver opens the target with FileMode.Create
        // before it observes the token, so a stop in the middle of the save would leave a truncated picture.
        cancellationToken.ThrowIfCancellationRequested();
        await using (tile.ConfigureAwait(false))
        {
            await _saveImage(channel, tile, ImageSniffer.Png, CancellationToken.None).ConfigureAwait(false);
        }

        // ChannelManager.GetChannel creates the channel with an empty ParentId and CreateItem(item, null), so the parent is
        // null here; UpdateItemsAsync accepts that (GetTopFolderContentType(null) is null). GetItemById(Guid.Empty) throws.
        var parent = channel.ParentId == Guid.Empty ? null : _libraryManager.GetItemById(channel.ParentId);
        await _libraryManager.UpdateItemAsync(channel, parent!, ItemUpdateType.ImageUpdate, CancellationToken.None).ConfigureAwait(false);
        _logger.LogInformation("Replaced the old tile picture of {Name} with the current Jellywave tile", channel.Name);
        return true;
    }
}
