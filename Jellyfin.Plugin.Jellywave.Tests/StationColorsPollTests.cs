using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Api;
using Jellyfin.Plugin.Jellywave.Configuration;
using Jellyfin.Plugin.Jellywave.Services;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// Station colours, card C1, through the real poll: with <see cref="PluginConfiguration.StationColorsEnabled"/> on, the
/// poller reads the effective theme id from <c>/api/state</c> (<c>theme.active</c>: the show's theme, else the station's)
/// and stores that theme, checked, beside the station's state; the Feed route hands it to the page. Off (the default),
/// the server never asks <c>/api/themes</c> and the Feed carries no theme; turning it off clears a station's theme the
/// next time the poller asks it (an idle station's state is cleared anyway). The web controller never reads the configuration (card S-b), so the gate lives in the poller.
/// </summary>
public class StationColorsPollTests
{
    private const string Host = "a.example";

    [Fact]
    public async Task Off_by_default_the_themes_route_is_never_asked_and_no_theme_is_stored()
    {
        var s = new Server();
        Assert.False(new PluginConfiguration().StationColorsEnabled);

        await s.PollAsync();

        Assert.Contains(Host + "/api/state", s.Http.Seen);
        Assert.DoesNotContain(Host + "/api/themes", s.Http.Seen);
        Assert.Null(s.Snapshot().Theme);
    }

    [Fact]
    public async Task On_the_effective_theme_is_stored_checked()
    {
        var s = new Server();
        s.Config.StationColorsEnabled = true;

        await s.PollAsync();

        var theme = s.Snapshot().Theme;
        Assert.NotNull(theme);
        Assert.Equal("night", theme.Id);
        Assert.Equal("dark", theme.Mode);
        Assert.Equal("#ff0000", theme.Tokens["accent"]);
        Assert.False(theme.Tokens.ContainsKey("bg"));   // url(...) never leaves the server
        Assert.Single(s.Http.Seen, r => r == Host + "/api/themes");
    }

    [Fact]
    public async Task A_show_change_switches_the_theme_from_the_same_copy()
    {
        var s = new Server();
        s.Config.StationColorsEnabled = true;
        await s.PollAsync();

        s.Http.Active = "day";
        await s.PollAsync();

        Assert.Equal("day", s.Snapshot().Theme!.Id);
        Assert.Single(s.Http.Seen, r => r == Host + "/api/themes");
    }

    [Fact]
    public async Task Turning_it_off_clears_the_stored_theme_at_the_next_poll_without_asking()
    {
        var s = new Server();
        s.Config.StationColorsEnabled = true;
        await s.PollAsync();
        Assert.NotNull(s.Snapshot().Theme);

        s.Config.StationColorsEnabled = false;
        s.Http.Seen.Clear();
        await s.PollAsync();

        Assert.Null(s.Snapshot().Theme);
        Assert.DoesNotContain(Host + "/api/themes", s.Http.Seen);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    public async Task Turning_it_off_clears_the_theme_even_while_the_state_fetch_fails_or_answers_nothing(string? state)
    {
        // RA R1: the state failure and the JSON null returned before the theme step, so the theme stayed.
        var s = new Server();
        s.Config.StationColorsEnabled = true;
        await s.PollAsync();
        Assert.NotNull(s.Snapshot().Theme);

        s.Config.StationColorsEnabled = false;
        s.Http.StateBody = state;   // null: 502
        await s.PollAsync();

        Assert.NotNull(s.Snapshot().Feed);
        Assert.Null(s.Snapshot().Theme);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"theme\":null}")]
    [InlineData("{\"theme\":{\"active\":\"\"}}")]
    [InlineData("{\"theme\":{\"active\":\"../etc\"}}")]
    public async Task A_state_without_a_usable_theme_id_stores_none_and_asks_nothing(string state)
    {
        var s = new Server();
        s.Config.StationColorsEnabled = true;
        s.Http.StateBody = state;

        await s.PollAsync();

        Assert.Null(s.Snapshot().Theme);
        Assert.DoesNotContain(Host + "/api/themes", s.Http.Seen);
    }

    [Fact]
    public async Task A_failing_themes_route_costs_no_warning_and_keeps_the_feed()
    {
        var s = new Server();
        s.Config.StationColorsEnabled = true;
        s.Http.ThemesDown = true;

        await s.PollAsync();

        Assert.Null(s.Snapshot().Theme);
        Assert.NotNull(s.Snapshot().Feed);
        Assert.Empty(s.Log.At(LogLevel.Warning));
        Assert.Empty(s.Log.At(LogLevel.Error));
    }

    [Fact]
    public async Task A_failing_state_fetch_keeps_the_theme()
    {
        var s = new Server();
        s.Config.StationColorsEnabled = true;
        await s.PollAsync();

        s.Http.StateBody = null;   // 502
        await s.PollAsync();

        Assert.Equal("night", s.Snapshot().Theme!.Id);
    }

    [Fact]
    public async Task A_theme_id_the_station_does_not_list_stores_none()
    {
        var s = new Server();
        s.Config.StationColorsEnabled = true;
        await s.PollAsync();

        s.Http.Active = "gone";
        await s.PollAsync();

        Assert.Null(s.Snapshot().Theme);
    }

    [Fact]
    public async Task A_new_station_url_drops_the_theme()
    {
        var s = new Server();
        s.Config.StationColorsEnabled = true;
        await s.PollAsync();
        var oldKey = s.Key();

        s.Config.Stations[0].BaseUrl = "http://b.example";
        s.Http.ThemesDown = true;
        await s.PollAsync();

        Assert.Null(s.Snapshot().Theme);
        Assert.True(s.State.Snapshot(oldKey).OtherOrigin);
    }

    [Fact]
    public async Task A_station_that_leaves_the_list_leaves_the_theme_cache()
    {
        var s = new Server();
        s.Config.StationColorsEnabled = true;
        await s.PollAsync();
        Assert.Equal(1, s.Themes.GateCount);

        s.Config.Stations.Clear();
        await s.PollAsync();

        Assert.Equal(0, s.Themes.GateCount);
    }

    [Fact]
    public void The_state_stores_a_theme_only_under_the_current_origin()
    {
        var state = new NowPlayingState();
        var key = StationKey.Of("a", new Uri("http://a.example/"));
        var other = StationKey.Of("a", new Uri("http://b.example/"));
        var theme = new StationTheme("night", "dark", new Dictionary<string, string> { ["accent"] = "#ff0000" });

        Assert.False(state.UpdateStationTheme(key, theme));   // nothing heard yet
        state.Update(key, new NowPlayingFeed(), DateTime.UtcNow);
        Assert.False(state.UpdateStationTheme(other, theme));
        Assert.True(state.UpdateStationTheme(key, theme));
        Assert.Same(theme, state.Snapshot(key).Theme);

        Assert.True(state.UpdateStationTheme(key, null));
        Assert.Null(state.Snapshot(key).Theme);
        Assert.NotNull(state.Snapshot(key).Feed);
    }

    [Fact]
    public async Task The_feed_route_hands_the_stored_theme_to_the_page_and_nothing_for_another_station()
    {
        var h = new MultiStationHarness();
        var theme = new StationTheme("night", "dark", new Dictionary<string, string> { ["accent"] = "#ff0000", ["ink"] = "#eeeeee" });
        Assert.True(h.State.UpdateStationTheme(MultiStationHarness.KeyOf("live", MultiStationHarness.HostLive), theme));

        var live = WebRoute.Value<FeedResponse>(await h.RunAsync(nameof(JellywaveWebController.Feed), "live"));
        var two = WebRoute.Value<FeedResponse>(await h.RunAsync(nameof(JellywaveWebController.Feed), "two"));

        Assert.NotNull(live.Theme);
        Assert.IsType<FeedTheme>(live.Theme);   // RA R2: the route's own answer type, walked by the IL rule
        Assert.Equal("night", live.Theme.Id);
        Assert.Equal("dark", live.Theme.Mode);
        Assert.Equal("#eeeeee", live.Theme.Tokens["ink"]);
        Assert.NotSame(theme.Tokens, live.Theme.Tokens);
        Assert.Null(two.Theme);
    }

    private sealed class Stations : HttpMessageHandler
    {
        public List<string> Seen { get; } = new();

        public string Active { get; set; } = "night";

        /// <summary>Gets or sets the state body; null answers 502. Defaults to the one naming <see cref="Active"/>.</summary>
        public string? StateBody { get; set; } = string.Empty;

        public bool ThemesDown { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri!.Host;
            var path = request.RequestUri.AbsolutePath;
            lock (Seen)
            {
                Seen.Add(host + path);
            }

            var body = path switch
            {
                "/api/now-playing" => "{\"nowPlaying\":{\"artist\":\"A\",\"title\":\"T\"},\"streamOnline\":true}",
                "/api/state" => StateBody is null ? null : StateBody.Length > 0 ? StateBody : "{\"theme\":{\"active\":\"" + Active + "\"}}",
                "/api/themes" when !ThemesDown =>
                    "{\"themes\":[" +
                    "{\"id\":\"night\",\"mode\":\"dark\",\"tokens\":{\"--accent\":\"#ff0000\",\"--bg\":\"url(https://tracker.example/p.gif)\"}}," +
                    "{\"id\":\"day\",\"mode\":\"light\",\"tokens\":{\"--accent\":\"#0000ff\",\"--bg\":\"#ffffff\"}}]}",
                _ => null
            };
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class RecordingLogger : ILogger<NowPlayingService>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries)
            {
                Entries.Add((logLevel, formatter(state, exception)));
            }
        }

        public List<string> At(LogLevel level)
        {
            lock (Entries)
            {
                return Entries.Where(e => e.Level == level).Select(e => e.Message).ToList();
            }
        }
    }

    private sealed class StubFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public StubFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class Server
    {
        private const string Tile = "Live Radio";

        public Server()
        {
            var channel = new Channel { Id = Library.IdFor("Channel " + Tile, typeof(Channel)), Name = Tile };
            Library.Items[channel.Id] = channel;
            var client = new StationClient(new StubFactory(Http));
            Poller = new NowPlayingService(
                client,
                State,
                new LiveItemArtwork(client, SaveImageAsync, NullLogger<LiveItemArtwork>.Instance),
                new StationLogos(client, SaveImageAsync, NullLogger<StationLogos>.Instance, TimeProvider.System),
                new LiveItemFinder(Library.Manager, () => new List<IChannel>(), NullLogger<LiveItemFinder>.Instance),
                new PollerHealth(),
                new ScheduleCache(client),
                Library.Manager,
                null!,
                Log,
                () => Config,
                TimeProvider.System,
                StationDemand.EveryStation(),
                themes: Themes = new ThemeCache(client));
            Config.Stations.Add(new StationDefinition { Id = "a", Name = "Radio A", BaseUrl = "http://" + Host });
            var item = new Audio { Id = Guid.NewGuid(), ExternalId = "a" };
            Library.ListedItems.Add(item);
        }

        public FakeLibrary Library { get; } = FakeLibrary.Create();

        public Stations Http { get; } = new();

        public NowPlayingState State { get; } = new();

        public RecordingLogger Log { get; } = new();

        public NowPlayingService Poller { get; }

        public ThemeCache Themes { get; private set; } = null!;

        public PluginConfiguration Config { get; } = new() { LibraryName = Tile };

        public StationKey Key() => StationKey.Of("a", new Uri(Config.Stations[0].BaseUrl!.TrimEnd('/') + "/"));

        public NowPlayingSnapshot Snapshot() => State.Snapshot(Key());

        public Task PollAsync() => Poller.PollOnceAsync(CancellationToken.None);

        private static Task SaveImageAsync(BaseItem item, Stream stream, string mime, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
