using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// Saves a station item's new Primary picture without leaving the database pointing at a deleted file (card C4).
/// Jellyfin 12.4's <c>ImageSaver</c> names the file after its type (<c>poster.jpg</c>, <c>poster.png</c>) and, when
/// the type changes, deletes the item's current file right after writing the new one, while the database row still
/// points at the old file until the caller saves the item. Audio items are never kept in <c>LibraryManager</c>'s memory
/// cache, so every picture request reads that row, and one landing in the gap failed with "Could not find file".
/// <see cref="SaveAsync"/> therefore takes the current picture off the caller's own copy of the item (a fresh copy from
/// an item query, seen by nobody else until saved), so <c>ImageSaver</c> has nothing to delete, and remembers the old
/// file; <see cref="DeleteReplaced"/>, called once the item is saved, deletes it.
/// </summary>
public sealed class ItemImageSwap
{
    private readonly Func<BaseItem, Stream, string, CancellationToken, Task> _saveImage;
    private readonly ILogger<ItemImageSwap> _logger;
    private readonly ConditionalWeakTable<BaseItem, List<string>> _replaced = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemImageSwap"/> class. DI resolves this constructor.
    /// </summary>
    /// <param name="providerManager">The provider manager that saves item images.</param>
    /// <param name="logger">The logger.</param>
    public ItemImageSwap(IProviderManager providerManager, ILogger<ItemImageSwap> logger)
        : this((item, stream, mime, ct) => providerManager.SaveImage(item, stream, mime, ImageType.Primary, null, ct), logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemImageSwap"/> class with an explicit image saver (tests).
    /// </summary>
    /// <param name="saveImage">Saves a stream as the item's Primary image.</param>
    /// <param name="logger">The logger.</param>
    internal ItemImageSwap(Func<BaseItem, Stream, string, CancellationToken, Task> saveImage, ILogger<ItemImageSwap> logger)
    {
        _saveImage = saveImage;
        _logger = logger;
    }

    /// <summary>
    /// Saves the stream as the item's Primary picture, keeping the item's current picture file on disk. On a failed
    /// save the item's pictures are as they were.
    /// </summary>
    /// <param name="item">The item, as read for this update (not yet saved).</param>
    /// <param name="stream">The picture.</param>
    /// <param name="mimeType">The picture's media type.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The task.</returns>
    public async Task SaveAsync(BaseItem item, Stream stream, string mimeType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        var before = item.ImageInfos;
        var current = item.GetImageInfo(ImageType.Primary, 0);
        var keep = current is { IsLocalFile: true } && !string.IsNullOrEmpty(current.Path) ? current : null;
        if (keep is not null)
        {
            item.RemoveImage(keep);
        }

        try
        {
            await _saveImage(item, stream, mimeType, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            item.ImageInfos = before;
            throw;
        }

        if (keep is not null)
        {
            var replaced = _replaced.GetOrCreateValue(item);
            lock (replaced)
            {
                replaced.Add(keep.Path);
            }
        }
    }

    /// <summary>
    /// Deletes the picture files the item's new picture replaced. Call it only after the item is saved: until then the
    /// database points at the old file. Only files in the folder of the item's current picture are deleted, never the
    /// current one; a delete that fails is left for good (a few KB) and logged at Debug.
    /// </summary>
    /// <param name="item">The item, as just saved.</param>
    public void DeleteReplaced(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!_replaced.TryGetValue(item, out var replaced))
        {
            return;
        }

        _replaced.Remove(item);
        var current = item.GetImageInfo(ImageType.Primary, 0);
        var folder = current is { IsLocalFile: true } ? Path.GetDirectoryName(current.Path) : null;
        string[] paths;
        lock (replaced)
        {
            paths = replaced.ToArray();
        }

        foreach (var path in paths)
        {
            if (folder is null
                || string.Equals(path, current!.Path, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetDirectoryName(path), folder, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                File.Delete(path);
                _logger.LogDebug("Deleted the replaced picture {Path}", path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not delete the replaced picture {Path}; it stays", path);
            }
        }
    }
}
