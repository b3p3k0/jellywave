using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Services;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// Station colours, card C1: <see cref="ThemeCache"/> holds each SUB/WAVE station's <c>/api/themes</c>, checked through
/// <see cref="StationColors"/>, for <see cref="ThemeCache.Lifetime"/>. A theme id the copy lacks (a theme added since)
/// asks again at most once per <see cref="ThemeCache.EarlyRefetchDelay"/>. A failure keeps the same station's copy, a new
/// station URL drops it, and stations never share a copy.
/// </summary>
public class ThemeCacheTests
{
    private const string StationA = "http://station-a.example";
    private const string StationB = "http://station-b.example";

    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task The_active_theme_comes_back_checked_and_the_copy_is_served_without_asking_again()
    {
        var h = new Harness();

        var theme = await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);
        var again = await h.Cache.GetAsync("a", new Uri(StationA + "/"), "day", None);

        Assert.NotNull(theme);
        Assert.Equal("night", theme.Id);
        Assert.Equal("dark", theme.Mode);
        Assert.Equal("#ff0000", theme.Tokens["accent"]);
        Assert.False(theme.Tokens.ContainsKey("bg"));   // the station sent url(...) there
        Assert.Equal("day", again!.Id);
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));
    }

    [Fact]
    public async Task After_the_lifetime_the_station_is_asked_again()
    {
        var h = new Harness();
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);

        h.Clock.Now += ThemeCache.Lifetime - TimeSpan.FromSeconds(1);
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));

        h.Clock.Now += TimeSpan.FromSeconds(1);
        h.Station.Accent["station-a.example"] = "#00ff00";
        var fresh = await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);
        Assert.Equal(2, h.Station.Count("station-a.example/api/themes"));
        Assert.Equal("#00ff00", fresh!.Tokens["accent"]);
    }

    [Fact]
    public async Task An_id_the_copy_lacks_asks_again_at_most_once_per_early_refetch_delay()
    {
        var h = new Harness();
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);

        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "added", None));
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));   // the first fetch was just now

        h.Clock.Now += ThemeCache.EarlyRefetchDelay;
        h.Station.Extra["station-a.example"] = "added";
        var added = await h.Cache.GetAsync("a", new Uri(StationA + "/"), "added", None);
        Assert.Equal("added", added!.Id);
        Assert.Equal(2, h.Station.Count("station-a.example/api/themes"));

        h.Clock.Now += TimeSpan.FromSeconds(1);
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "still-missing", None));
        h.Clock.Now += ThemeCache.EarlyRefetchDelay - TimeSpan.FromSeconds(2);
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "still-missing", None));
        Assert.Equal(2, h.Station.Count("station-a.example/api/themes"));
    }

    [Fact]
    public async Task A_failure_keeps_the_copy_and_asks_again_after_the_retry_delay()
    {
        var h = new Harness();
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);
        h.Clock.Now += ThemeCache.Lifetime;
        h.Station.Down.Add("station-a.example");

        var stale = await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);
        Assert.Equal("night", stale!.Id);
        Assert.Equal(2, h.Station.Count("station-a.example/api/themes"));

        h.Clock.Now += ThemeCache.RetryDelay - TimeSpan.FromSeconds(1);
        Assert.NotNull(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None));
        Assert.Equal(2, h.Station.Count("station-a.example/api/themes"));

        h.Clock.Now += TimeSpan.FromSeconds(1);
        Assert.NotNull(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None));
        Assert.Equal(3, h.Station.Count("station-a.example/api/themes"));
    }

    [Fact]
    public async Task Without_a_copy_a_failure_throws_once_and_is_not_retried_for_the_retry_delay()
    {
        var h = new Harness();
        h.Station.Down.Add("station-a.example");

        await Assert.ThrowsAsync<HttpRequestException>(() => h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None));
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None));
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));

        h.Clock.Now += ThemeCache.RetryDelay;
        h.Station.Down.Clear();
        Assert.Equal("night", (await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None))!.Id);
        Assert.Equal(2, h.Station.Count("station-a.example/api/themes"));
    }

    [Fact]
    public async Task A_station_without_the_themes_route_is_asked_again_only_after_the_lifetime()
    {
        var h = new Harness();
        h.Station.NotFound.Add("station-a.example");

        await Assert.ThrowsAsync<HttpRequestException>(() => h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None));
        h.Clock.Now += ThemeCache.Lifetime - TimeSpan.FromSeconds(1);
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None));
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));

        h.Clock.Now += TimeSpan.FromSeconds(1);
        await Assert.ThrowsAsync<HttpRequestException>(() => h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None));
        Assert.Equal(2, h.Station.Count("station-a.example/api/themes"));
    }

    [Fact]
    public async Task A_new_station_url_drops_the_copy_even_when_the_new_station_fails()
    {
        var h = new Harness();
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);
        h.Station.Down.Add("station-b.example");

        await Assert.ThrowsAsync<HttpRequestException>(() => h.Cache.GetAsync("a", new Uri(StationB + "/"), "night", None));
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationB + "/"), "night", None));
    }

    [Fact]
    public async Task Stations_never_share_a_copy()
    {
        var h = new Harness();
        h.Station.Accent["station-b.example"] = "#0000ff";

        var a = await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);
        var b = await h.Cache.GetAsync("b", new Uri(StationB + "/"), "night", None);

        Assert.Equal("#ff0000", a!.Tokens["accent"]);
        Assert.Equal("#0000ff", b!.Tokens["accent"]);
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));
        Assert.Equal(1, h.Station.Count("station-b.example/api/themes"));
    }

    [Fact]
    public async Task Retain_drops_the_copies_of_stations_no_longer_listed()
    {
        var h = new Harness();
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);
        await h.Cache.GetAsync("b", new Uri(StationB + "/"), "night", None);

        h.Cache.Retain(new HashSet<string> { "b" });
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);
        await h.Cache.GetAsync("b", new Uri(StationB + "/"), "night", None);

        Assert.Equal(2, h.Station.Count("station-a.example/api/themes"));
        Assert.Equal(1, h.Station.Count("station-b.example/api/themes"));
        Assert.Equal(2, h.Cache.GateCount);
        h.Cache.Retain(new HashSet<string>());
        Assert.Equal(0, h.Cache.GateCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("../x")]
    [InlineData("Night")]
    public async Task An_id_outside_the_rule_asks_nothing(string id)
    {
        var h = new Harness();

        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), id, None));
        Assert.Empty(h.Station.Seen);
    }

    [Fact]
    public async Task Broken_entries_are_skipped_the_first_of_a_repeated_id_wins_and_the_copy_is_bounded()
    {
        var h = new Harness();
        var entries = new List<string>
        {
            "null",
            "{\"id\":\"dup\",\"mode\":\"dark\",\"tokens\":{\"--accent\":\"#111111\"}}",
            "{\"id\":\"dup\",\"mode\":\"dark\",\"tokens\":{\"--accent\":\"#222222\"}}",
            "{\"id\":\"numbers\",\"mode\":\"dark\",\"tokens\":{\"--accent\":7,\"--bg\":\"#000\"}}",
            "{\"id\":\"no-tokens\",\"mode\":\"dark\"}",
        };
        entries.AddRange(Enumerable.Range(0, ThemeCache.MaxThemes).Select(i => "{\"id\":\"t" + i + "\",\"mode\":\"dark\",\"tokens\":{\"--accent\":\"#333333\"}}"));
        h.Station.Body["station-a.example"] = "{\"themes\":[" + string.Join(',', entries) + "]}";

        Assert.Equal("#111111", (await h.Cache.GetAsync("a", new Uri(StationA + "/"), "dup", None))!.Tokens["accent"]);
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "numbers", None));
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "no-tokens", None));
        Assert.NotNull(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "t0", None));
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "t" + (ThemeCache.MaxThemes - 1), None));
    }

    [Fact]
    public async Task An_answer_that_is_not_the_expected_json_counts_as_a_station_without_themes()
    {
        var h = new Harness();
        h.Station.Body["station-a.example"] = "null";

        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None));
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None));
        h.Clock.Now += ThemeCache.EarlyRefetchDelay * 2;
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None));
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));   // the fetch found no such theme: asked again after the lifetime
    }

    [Fact]
    public async Task A_pin_to_a_theme_the_station_no_longer_lists_paints_the_station_default_and_is_not_asked_about_every_minute()
    {
        // RA S1: SUB/WAVE's /state keeps a show's pin to a deleted theme; its player then paints the station default.
        var h = new Harness();
        h.Station.StationDefault["station-a.example"] = "day";

        var theme = await h.Cache.GetAsync("a", new Uri(StationA + "/"), "deleted", None);
        Assert.Equal("day", theme!.Id);
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));

        h.Clock.Now += ThemeCache.EarlyRefetchDelay * 3;
        Assert.Equal("day", (await h.Cache.GetAsync("a", new Uri(StationA + "/"), "deleted", None))!.Id);
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));   // confirmed absent by the fetch: no early refetch

        h.Clock.Now = h.Clock.Now - (ThemeCache.EarlyRefetchDelay * 3) + ThemeCache.Lifetime;
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "deleted", None);
        Assert.Equal(2, h.Station.Count("station-a.example/api/themes"));
    }

    [Fact]
    public async Task An_id_found_absent_is_asked_about_again_early_once_a_later_fetch_forgot_it()
    {
        var h = new Harness();
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "later", None);   // fetch 1: absent
        h.Clock.Now += ThemeCache.Lifetime;
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);   // fetch 2: a new copy, nothing confirmed absent
        h.Station.Extra["station-a.example"] = "later";

        h.Clock.Now += ThemeCache.EarlyRefetchDelay;
        Assert.Equal("later", (await h.Cache.GetAsync("a", new Uri(StationA + "/"), "later", None))!.Id);
        Assert.Equal(3, h.Station.Count("station-a.example/api/themes"));
    }

    [Fact]
    public async Task A_theme_added_after_the_copy_shows_the_default_until_the_early_refetch_finds_it()
    {
        var h = new Harness();
        h.Station.StationDefault["station-a.example"] = "day";
        await h.Cache.GetAsync("a", new Uri(StationA + "/"), "night", None);

        h.Station.Extra["station-a.example"] = "added";
        Assert.Equal("day", (await h.Cache.GetAsync("a", new Uri(StationA + "/"), "added", None))!.Id);
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));

        h.Clock.Now += ThemeCache.EarlyRefetchDelay;
        Assert.Equal("added", (await h.Cache.GetAsync("a", new Uri(StationA + "/"), "added", None))!.Id);
        Assert.Equal(2, h.Station.Count("station-a.example/api/themes"));
    }

    [Fact]
    public async Task A_listed_theme_the_check_refuses_gives_none_and_no_early_refetch()
    {
        // RA S2: a refused theme is listed, not new, so it must not cost a fetch a minute.
        var h = new Harness();
        h.Station.Body["station-a.example"] = "{\"stationDefault\":\"day\",\"themes\":[" +
            "{\"id\":\"refused\",\"mode\":\"dark\",\"tokens\":{\"--accent\":\"var(--x)\"}}," +
            "{\"id\":\"day\",\"mode\":\"light\",\"tokens\":{\"--accent\":\"#0000ff\"}}]}";

        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "refused", None));
        h.Clock.Now += ThemeCache.EarlyRefetchDelay * 2;
        Assert.Null(await h.Cache.GetAsync("a", new Uri(StationA + "/"), "refused", None));
        Assert.Equal(1, h.Station.Count("station-a.example/api/themes"));
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Answers <c>/api/themes</c> per host: "night" (dark) and "day" (light), plus one extra id when set.</summary>
    private sealed class Stations : HttpMessageHandler
    {
        private readonly object _gate = new();

        public HashSet<string> Down { get; } = new();

        public HashSet<string> NotFound { get; } = new();

        public Dictionary<string, string> Accent { get; } = new();

        public Dictionary<string, string> Extra { get; } = new();

        public Dictionary<string, string> Body { get; } = new();

        public Dictionary<string, string> StationDefault { get; } = new();

        public List<string> Seen { get; } = new();

        public int Count(string request)
        {
            lock (_gate)
            {
                return Seen.Count(s => s == request);
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri!.Host;
            lock (_gate)
            {
                Seen.Add(host + request.RequestUri.AbsolutePath);
            }

            if (Down.Contains(host))
            {
                throw new HttpRequestException("connection refused");
            }

            if (NotFound.Contains(host))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var accent = Accent.GetValueOrDefault(host, "#ff0000");
            var themes = new List<string>
            {
                "{\"id\":\"night\",\"name\":\"Night\",\"mode\":\"dark\",\"tokens\":{\"--accent\":\"" + accent + "\",\"--bg\":\"url(https://tracker.example/p.gif)\",\"--ink\":\"#eeeeee\"}}",
                "{\"id\":\"day\",\"name\":\"Day\",\"mode\":\"light\",\"tokens\":{\"--accent\":\"" + accent + "\",\"--bg\":\"#ffffff\"}}",
            };
            if (Extra.TryGetValue(host, out var extra))
            {
                themes.Add("{\"id\":\"" + extra + "\",\"mode\":\"dark\",\"tokens\":{\"--accent\":\"#123456\"}}");
            }

            var stationDefault = StationDefault.TryGetValue(host, out var d) ? "\"stationDefault\":\"" + d + "\"," : string.Empty;
            var json = Body.GetValueOrDefault(host) ?? "{\"active\":\"night\"," + stationDefault + "\"themes\":[" + string.Join(',', themes) + "]}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class StubFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public StubFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class Harness
    {
        public Harness()
        {
            Cache = new ThemeCache(new StationClient(new StubFactory(Station)), Clock);
        }

        public Stations Station { get; } = new();

        public ManualClock Clock { get; } = new();

        public ThemeCache Cache { get; }
    }
}
