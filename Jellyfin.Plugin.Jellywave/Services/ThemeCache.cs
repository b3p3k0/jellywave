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
/// old station's themes; fetches serialized per station; a failure keeps the same station's copy. A theme id the station
/// did not list (a theme the operator just added) asks the station again, at most once per
/// <see cref="EarlyRefetchDelay"/>; an id a fetch has just confirmed absent (a show pinned to a deleted theme) is not asked
/// about again before the lifetime ends, and paints the station's default, as SUB/WAVE's player does.
/// Asked only by the poller, for a station it is asking anyway, and only with the setting on.
/// </summary>
public sealed class ThemeCache : IDisposable
{
    /// <summary>The most themes kept per station; the rest of a longer list is ignored.</summary>
    public const int MaxThemes = 64;

    /// <summary>The most theme ids remembered as listed per station (refused themes included).</summary>
    public const int MaxListedIds = 256;

    /// <summary>The most theme ids remembered as confirmed absent per copy; past it an unknown id is asked about once a minute.</summary>
    public const int MaxAbsentIds = 64;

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
            else if (now - entry.FetchedUtc < Lifetime && !WantsEarlyRefetch(entry, themeId, now))
            {
                return Pick(entry, themeId);
            }

            entry.AttemptUtc = now;
            try
            {
                Store(entry, await _stationClient.GetThemesAsync(baseUrl, cancellationToken).ConfigureAwait(false));
                entry.FetchedUtc = now;
                if (!entry.Listed.Contains(themeId) && entry.Absent.Count < MaxAbsentIds)
                {
                    // Checked just now: a pin to a deleted theme is not asked about again before the lifetime ends.
                    entry.Absent.Add(themeId);
                }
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

            return Pick(entry, themeId);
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

    /// <summary>
    /// Whether the copy should be fetched again before its lifetime: the id is not one the station listed (a theme added
    /// since), no fetch since the copy found it absent, and the last fetch is at least <see cref="EarlyRefetchDelay"/> ago.
    /// A listed theme the check refused is listed, so it costs no early fetch (RA S2).
    /// </summary>
    private static bool WantsEarlyRefetch(Entry entry, string themeId, DateTime now)
        => !entry.Listed.Contains(themeId) && !entry.Absent.Contains(themeId) && now - entry.AttemptUtc >= EarlyRefetchDelay;

    /// <summary>
    /// The theme to paint for an id: the station's own theme when it lists the id (null when the check refused it);
    /// otherwise the station's default, which SUB/WAVE's player paints for a show pinned to a deleted theme (RA S1).
    /// </summary>
    private static StationTheme? Pick(Entry entry, string themeId)
    {
        if (entry.Themes is null)
        {
            return null;
        }

        if (entry.Listed.Contains(themeId))
        {
            return entry.Themes.GetValueOrDefault(themeId);
        }

        return entry.DefaultId is null ? null : entry.Themes.GetValueOrDefault(entry.DefaultId);
    }

    /// <summary>
    /// Replaces the copy: the themes the page may paint by id (the first of a repeated id, at most <see cref="MaxThemes"/>),
    /// every id the station listed (at most <see cref="MaxListedIds"/>), its default, and no id confirmed absent yet.
    /// </summary>
    private static void Store(Entry entry, ThemeList? list)
    {
        var themes = new Dictionary<string, StationTheme>(StringComparer.Ordinal);
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list?.Themes ?? [])
        {
            if (listed.Count < MaxListedIds && StationColors.IsThemeId(item?.Id))
            {
                listed.Add(item!.Id!);
            }

            if (themes.Count < MaxThemes && StationColors.Resolve(item) is { } theme)
            {
                themes.TryAdd(theme.Id, theme);
            }
        }

        entry.Themes = themes;
        entry.Listed = listed;
        entry.DefaultId = StationColors.IsThemeId(list?.StationDefault) ? list!.StationDefault : null;
        entry.Absent.Clear();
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

        public HashSet<string> Listed { get; set; } = new(StringComparer.Ordinal);

        public HashSet<string> Absent { get; } = new(StringComparer.Ordinal);

        public string? DefaultId { get; set; }

        public DateTime FetchedUtc { get; set; }

        public DateTime AttemptUtc { get; set; }

        public DateTime NoCopyRetryUtc { get; set; }
    }
}
