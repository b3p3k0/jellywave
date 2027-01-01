using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// Each SUB/WAVE station's themes (<c>GET /api/themes</c>) for station colours (card C1), checked through
/// <see cref="StationColors"/> when fetched, so only themes the page may paint are kept. Modelled on
/// <see cref="ScheduleCache"/>: one copy per station id, kept with its station origin, so a new base URL never serves the
/// old station's themes; fetches serialized per station; a failure keeps the same station's copy. A theme id the copy
/// lacks (a theme the operator just added) asks the station again, at most once per <see cref="EarlyRefetchDelay"/>.
/// Asked only by the poller, for a station it is asking anyway, and only with the setting on.
/// </summary>
public sealed class ThemeCache : IDisposable
{
    /// <summary>The most themes kept per station; the rest of a longer list is ignored.</summary>
    public const int MaxThemes = 64;

    /// <summary>How long a fetched copy is served before the station is asked again.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>The shortest wait between two fetches when the active theme id is not in the copy.</summary>
    public static readonly TimeSpan EarlyRefetchDelay = TimeSpan.FromMinutes(1);

    /// <summary>How long after a failed fetch the station is asked again (<see cref="Lifetime"/> when it has no themes route).</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private readonly StationClient _stationClient;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SemaphoreSlim> _fetchGates = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="ThemeCache"/> class.
    /// </summary>
    /// <param name="stationClient">The station client.</param>
    public ThemeCache(StationClient stationClient)
        : this(stationClient, TimeProvider.System)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ThemeCache"/> class with an explicit clock (tests).
    /// </summary>
    /// <param name="stationClient">The station client.</param>
    /// <param name="clock">The clock.</param>
    internal ThemeCache(StationClient stationClient, TimeProvider clock)
    {
        _stationClient = stationClient;
        _clock = clock;
    }

    /// <summary>Gets the number of per-station fetch gates held (tests: <see cref="Retain"/> drops unlisted stations' gates).</summary>
    internal int GateCount
    {
        get
        {
            lock (_gate)
            {
                return _fetchGates.Count;
            }
        }
    }

    /// <summary>
    /// Gets one of a station's themes, from the copy when it is fresh. Station failures propagate when there is no copy
    /// of the same station to answer from; the next <see cref="RetryDelay"/> of calls then answer null without asking.
    /// </summary>
    /// <param name="stationId">The station id.</param>
    /// <param name="baseUrl">The station's parsed base URL.</param>
    /// <param name="themeId">The theme wanted (the station's effective theme).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The theme, or null when the station has no such theme the page may paint.</returns>
    public async Task<StationTheme?> GetAsync(string stationId, Uri baseUrl, string themeId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stationId);
        ArgumentNullException.ThrowIfNull(baseUrl);
        if (!StationColors.IsThemeId(themeId))
        {
            return null;
        }

        var origin = StationUrls.Origin(baseUrl);
        var fetchGate = FetchGateOf(stationId);
        await fetchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Entry entry;
            lock (_gate)
            {
                if (!_entries.TryGetValue(stationId, out entry!) || !string.Equals(entry.Origin, origin, StringComparison.Ordinal))
                {
                    entry = new Entry(origin);
                    _entries[stationId] = entry;
                }
            }

            var now = _clock.GetUtcNow().UtcDateTime;
            if (entry.Themes is null)
            {
                if (now < entry.NoCopyRetryUtc)
                {
                    return null;
                }
            }
            else if (now - entry.FetchedUtc < Lifetime && (entry.Themes.ContainsKey(themeId) || now - entry.AttemptUtc < EarlyRefetchDelay))
            {
                return entry.Themes.GetValueOrDefault(themeId);
            }

            entry.AttemptUtc = now;
            try
            {
                entry.Themes = Check(await _stationClient.GetThemesAsync(baseUrl, cancellationToken).ConfigureAwait(false));
                entry.FetchedUtc = now;
            }
            catch (Exception) when (entry.Themes is not null)
            {
                // Stale beats nothing; ask again after RetryDelay rather than on every poll.
                entry.FetchedUtc = now - Lifetime + RetryDelay;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // A station without the route (an older SUB/WAVE) is not asked again for a whole lifetime.
                entry.NoCopyRetryUtc = now + (ex is HttpRequestException { StatusCode: HttpStatusCode.NotFound } ? Lifetime : RetryDelay);
                throw;
            }

            return entry.Themes.GetValueOrDefault(themeId);
        }
        finally
        {
            fetchGate.Release();
        }
    }

    /// <summary>
    /// Drops the copies of every station not in <paramref name="stationIds"/> (removed, disabled or no longer listed).
    /// </summary>
    /// <param name="stationIds">The ids of the listed SUB/WAVE stations.</param>
    public void Retain(IReadOnlySet<string> stationIds)
    {
        ArgumentNullException.ThrowIfNull(stationIds);
        lock (_gate)
        {
            foreach (var id in new List<string>(_entries.Keys))
            {
                if (!stationIds.Contains(id))
                {
                    _entries.Remove(id);
                }
            }

            // As in ScheduleCache: a dropped gate may be held by a fetch in flight, so it is not disposed here.
            foreach (var id in new List<string>(_fetchGates.Keys))
            {
                if (!stationIds.Contains(id))
                {
                    _fetchGates.Remove(id);
                }
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var gate in _fetchGates.Values)
            {
                gate.Dispose();
            }

            _fetchGates.Clear();
        }
    }

    /// <summary>The themes the page may paint, by id: the first of a repeated id, at most <see cref="MaxThemes"/>.</summary>
    private static Dictionary<string, StationTheme> Check(ThemeList? list)
    {
        var themes = new Dictionary<string, StationTheme>(StringComparer.Ordinal);
        foreach (var entry in list?.Themes ?? [])
        {
            if (themes.Count == MaxThemes)
            {
                break;
            }

            var theme = StationColors.Resolve(entry);
            if (theme is not null)
            {
                themes.TryAdd(theme.Id, theme);
            }
        }

        return themes;
    }

    /// <summary>Gets the station's fetch gate, made on first use.</summary>
    private SemaphoreSlim FetchGateOf(string stationId)
    {
        lock (_gate)
        {
            if (!_fetchGates.TryGetValue(stationId, out var gate))
            {
                gate = new SemaphoreSlim(1, 1);
                _fetchGates[stationId] = gate;
            }

            return gate;
        }
    }

    /// <summary>One station's copy, under one origin.</summary>
    private sealed class Entry
    {
        public Entry(string origin) => Origin = origin;

        public string Origin { get; }

        public Dictionary<string, StationTheme>? Themes { get; set; }

        public DateTime FetchedUtc { get; set; }

        public DateTime AttemptUtc { get; set; }

        public DateTime NoCopyRetryUtc { get; set; }
    }
}
