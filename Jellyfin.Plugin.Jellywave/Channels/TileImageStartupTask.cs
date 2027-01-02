using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Services;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellywave.Channels;

/// <summary>
/// Runs <see cref="TileImageRefresh"/> once at startup (card T1), so a server that cached the old tile picture shows the
/// new one after the plugin update and a restart. A failure is a Warning: the tile keeps its picture and startup goes on.
/// </summary>
public sealed class TileImageStartupTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly TileImageRefresh _refresh;
    private readonly ILogger<TileImageStartupTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TileImageStartupTask"/> class.
    /// </summary>
    /// <param name="refresh">The tile picture check.</param>
    /// <param name="logger">The logger.</param>
    public TileImageStartupTask(TileImageRefresh refresh, ILogger<TileImageStartupTask> logger)
    {
        _refresh = refresh;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Jellywave tile picture";

    /// <inheritdoc />
    public string Key => "Jellywave.TileImage";

    /// <inheritdoc />
    public string Description => "Replaces the old Jellywave tile picture with the current one; a picture you set yourself stays (runs at startup).";

    /// <inheritdoc />
    public string Category => "Jellywave";

    /// <summary>Gets a value indicating whether the task is hidden: it runs at startup but is not listed under Dashboard → Scheduled Tasks (HI, card T1).</summary>
    public bool IsHidden => true;

    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <inheritdoc />
    public bool IsLogged => true;

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        try
        {
            await _refresh.RunAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not update the tile picture; the tile keeps its current picture");
        }
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo { Type = TaskTriggerInfoType.StartupTrigger };
    }
}
