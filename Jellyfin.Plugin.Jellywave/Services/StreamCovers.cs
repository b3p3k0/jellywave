using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// Saves the cover a plain stream names in <c>StreamUrl</c> as its item's Primary image. The URL comes from the station, not
/// from the admin, so this is opt-in (<c>PlainCoverArtEnabled</c>), uses the logo rules (http or https without userinfo or
/// fragment, no redirect followed, the bytes sniffed, the size capped) and connects only to public internet addresses
/// (<see cref="StationClient.GetStreamCoverAsync"/>, <see cref="PublicAddresses"/>). The URL is never logged. State is per
/// station id and holds one entry per listed plain stream at most.
/// </summary>
public sealed class StreamCovers
{
    /// <summary>
    /// Most cover downloads one poll starts (<see cref="BeginPoll"/>), as for logos: a station that names a new address
    /// with every title cannot hold up the poll's writes for more than this many downloads (8 s + 8 s each).
    /// </summary>
    public const int MaxDownloadsPerPoll = 2;

    /// <summary>How long a URL that gave no image is not asked for again.</summary>
    public static readonly TimeSpan FailedCoverRetry = TimeSpan.FromMinutes(30);

    private readonly StationClient _stationClient;
    private readonly Func<BaseItem, Stream, string, CancellationToken, Task> _saveImage;
    private readonly ILogger<StreamCovers> _logger;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _applied = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Url, DateTimeOffset Until)> _failed = new(StringComparer.Ordinal);
    private int _downloadsLeft = MaxDownloadsPerPoll;

    /// <summary>Initializes a new instance of the <see cref="StreamCovers"/> class. DI resolves this constructor.</summary>
    /// <param name="stationClient">The station client.</param>
    /// <param name="providerManager">The provider manager that saves item images.</param>
    /// <param name="logger">The logger.</param>
    public StreamCovers(StationClient stationClient, IProviderManager providerManager, ILogger<StreamCovers> logger)
        : this(stationClient, (item, stream, mime, ct) => providerManager.SaveImage(item, stream, mime, ImageType.Primary, null, ct), logger, TimeProvider.System)
    {
    }

    internal StreamCovers(StationClient stationClient, Func<BaseItem, Stream, string, CancellationToken, Task> saveImage, ILogger<StreamCovers> logger, TimeProvider clock)
    {
        _stationClient = stationClient;
        _saveImage = saveImage;
        _logger = logger;
        _clock = clock;
    }

    /// <summary>Starts a poll: up to <see cref="MaxDownloadsPerPoll"/> cover downloads may follow.</summary>
    public void BeginPoll()
    {
        lock (_gate)
        {
            _downloadsLeft = MaxDownloadsPerPoll;
        }
    }

    /// <summary>
    /// Downloads the cover unless the item already shows it. Over the poll's budget the download waits for a later poll:
    /// an item with an image keeps it meanwhile (a cover with no image), one without gets the logo path (null).
    /// </summary>
    /// <param name="stationId">The station id.</param>
    /// <param name="coverUrl">The URL the stream named, or null.</param>
    /// <param name="itemHasImage">Whether the item has a Primary image.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The cover, or null when there is none to show.</returns>
    public async Task<PreparedCover?> PrepareAsync(string stationId, string? coverUrl, bool itemHasImage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stationId);
        if (!StationUrls.TryParseLogoUrl(coverUrl, out var url) || url is null)
        {
            return null;
        }

        var wanted = url.AbsoluteUri;
        lock (_gate)
        {
            if (itemHasImage && _applied.TryGetValue(stationId, out var applied) && string.Equals(applied, wanted, StringComparison.Ordinal))
            {
                return new PreparedCover(stationId, wanted, null);
            }

            if (_failed.TryGetValue(stationId, out var failed) && string.Equals(failed.Url, wanted, StringComparison.Ordinal) && _clock.GetUtcNow() < failed.Until)
            {
                return null;
            }

            if (_downloadsLeft <= 0)
            {
                return itemHasImage ? new PreparedCover(stationId, wanted, null) : null;
            }

            _downloadsLeft--;
        }

        StationImage? image;
        try
        {
            image = await _stationClient.GetStreamCoverAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
        {
            image = null;
        }

        if (image is null)
        {
            _logger.LogDebug("Station {StationId}: the stream's cover address gave no usable image", stationId);
            lock (_gate)
            {
                _failed[stationId] = (wanted, _clock.GetUtcNow() + FailedCoverRetry);
            }

            return null;
        }

        return new PreparedCover(stationId, wanted, image);
    }

    /// <summary>Saves the prepared cover onto the station's item.</summary>
    /// <param name="item">The station's item.</param>
    /// <param name="prepared">The result of <see cref="PrepareAsync"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True when an image was saved.</returns>
    public async Task<bool> ApplyAsync(BaseItem item, PreparedCover prepared, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.Image is null)
        {
            return false;
        }

        // CancellationToken.None on purpose, as for logos: a save stopped half way leaves a truncated image.
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = prepared.Image.OpenStream();
        await _saveImage(item, stream, prepared.Image.MimeType, CancellationToken.None).ConfigureAwait(false);
        lock (_gate)
        {
            _applied[prepared.StationId] = prepared.Url;
        }

        return true;
    }

    /// <summary>
    /// Records that saving a downloaded cover failed (metadata folder not writable, disk full): its address waits
    /// <see cref="FailedCoverRetry"/> like one that gave no image, instead of being downloaded again every poll.
    /// </summary>
    /// <param name="prepared">The cover whose save failed.</param>
    public void SaveFailed(PreparedCover prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        lock (_gate)
        {
            _failed[prepared.StationId] = (prepared.Url, _clock.GetUtcNow() + FailedCoverRetry);
        }
    }

    /// <summary>Forgets what is applied: the item shows something else now.</summary>
    /// <param name="stationId">The station id.</param>
    public void Forget(string stationId)
    {
        lock (_gate)
        {
            _applied.Remove(stationId);
        }
    }

    /// <summary>Drops what is remembered of stations that are not listed plain streams.</summary>
    /// <param name="listedIds">The listed plain streams' ids.</param>
    public void Retain(IReadOnlySet<string> listedIds)
    {
        ArgumentNullException.ThrowIfNull(listedIds);
        lock (_gate)
        {
            foreach (var id in new List<string>(_applied.Keys))
            {
                if (!listedIds.Contains(id))
                {
                    _applied.Remove(id);
                }
            }

            foreach (var id in new List<string>(_failed.Keys))
            {
                if (!listedIds.Contains(id))
                {
                    _failed.Remove(id);
                }
            }
        }
    }
}
