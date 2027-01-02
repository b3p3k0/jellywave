using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Api;
using Jellyfin.Plugin.Jellywave.Configuration;
using Jellyfin.Plugin.Jellywave.Services;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// Card P2a: the nine Finn scenes replace the old wave as every station's own picture. They are embedded square JPEGs;
/// each station keeps one, different from the others while there are scenes to spare; a SUB/WAVE station shows its scene
/// when a track has no cover, and the configuration page loads them through an anonymous route that knows only the nine.
/// </summary>
public class StationScenesTests
{
    private static byte[] SceneBytes(string name)
    {
        using var stream = StationScenes.Open(name)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static PluginConfiguration WithStations(params string[] ids)
        => new() { Stations = new(ids.Select(id => new StationDefinition { Id = id, Kind = StationKind.Stream, StreamUrl = "https://cdn.example/" + id + ".mp3" }).ToList()) };

    [Fact]
    public void Nine_scenes_are_embedded_as_512_px_square_JPEGs()
    {
        Assert.Equal(9, StationScenes.Names.Count);
        Assert.Equal(StationScenes.Names.Count, StationScenes.Names.Distinct(StringComparer.Ordinal).Count());
        foreach (var name in StationScenes.Names)
        {
            var bytes = SceneBytes(name);
            Assert.Equal(StationScenes.MimeType, ImageSniffer.Identify(bytes, out var width, out var height));
            Assert.Equal((512L, 512L), (width, height));
            Assert.True(bytes.Length < 100 * 1024, name + " is " + bytes.Length + " bytes");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("DJ")]
    [InlineData("../logo")]
    [InlineData("finn-dj")]
    [InlineData("dj.jpg")]
    public void Only_the_nine_names_open(string name)
    {
        Assert.False(StationScenes.IsKnown(name));
        Assert.Null(StationScenes.Open(name));
    }

    [Fact]
    public void The_old_wave_is_no_longer_embedded()
    {
        Assert.DoesNotContain(typeof(StationScenes).Assembly.GetManifestResourceNames(), n => n.EndsWith(".logo.png", StringComparison.Ordinal));
    }

    [Fact]
    public void Stations_without_a_scene_get_different_ones_and_keep_those_they_have()
    {
        var config = WithStations("a", "b", "c", "d", "e");
        config.Stations[2].LogoScene = "campfire";

        Assert.True(StationScenes.AssignMissing(config));

        Assert.Equal("campfire", config.Stations[2].LogoScene);
        Assert.All(config.Stations, s => Assert.True(StationScenes.IsKnown(s.LogoScene)));
        Assert.Equal(5, config.Stations.Select(s => s.LogoScene).Distinct(StringComparer.Ordinal).Count());
        Assert.False(StationScenes.AssignMissing(config));   // a second pass finds nothing to do
    }

    [Fact]
    public void An_unknown_scene_name_is_replaced()
    {
        var config = WithStations("a");
        config.Stations[0].LogoScene = "wave";

        Assert.True(StationScenes.AssignMissing(config));
        Assert.True(StationScenes.IsKnown(config.Stations[0].LogoScene));
    }

    [Fact]
    public void More_stations_than_scenes_all_get_one_and_every_scene_is_used()
    {
        var config = WithStations(Enumerable.Range(0, 12).Select(i => "s" + i).ToArray());

        StationScenes.AssignMissing(config);

        Assert.All(config.Stations, s => Assert.True(StationScenes.IsKnown(s.LogoScene)));
        Assert.Equal(StationScenes.Names.Order(), config.Stations.Select(s => s.LogoScene).Distinct().Order());
    }

    [Fact]
    public void The_same_ids_get_the_same_scenes_and_a_lone_station_gets_the_one_its_id_points_at()
    {
        var first = WithStations("a", "b", "c");
        var second = WithStations("a", "b", "c");
        StationScenes.AssignMissing(first);
        StationScenes.AssignMissing(second);
        Assert.Equal(first.Stations.Select(s => s.LogoScene), second.Stations.Select(s => s.LogoScene));

        var lone = WithStations("x");
        var before = StationScenes.For(lone.Stations[0]);
        StationScenes.AssignMissing(lone);
        Assert.Equal(before, lone.Stations[0].LogoScene);
    }

    [Fact]
    public void The_logo_key_changes_with_the_scene_so_a_new_scene_is_saved()
    {
        var station = new StationDefinition { Id = "a", Kind = StationKind.SubWave, LogoScene = "dj" };
        var dj = StationLogos.KeyOf(station);
        station.LogoScene = "synth";

        Assert.NotEqual(dj, StationLogos.KeyOf(station));
    }

    [Fact]
    public async Task A_station_without_a_logo_is_given_its_own_scene_s_bytes()
    {
        var saved = new List<(string Mime, byte[] Bytes)>();
        var logos = new StationLogos(new StationClient(null!), async (_, stream, mime, ct) =>
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, ct);
            saved.Add((mime, copy.ToArray()));
        }, NullLogger<StationLogos>.Instance, TimeProvider.System);
        var station = new StationDefinition { Id = "a", Kind = StationKind.SubWave, LogoScene = "underwater" };

        var prepared = await logos.PrepareAsync(station, itemHasImage: false, CancellationToken.None);
        Assert.True(await logos.ApplyAsync(new Audio(), prepared!, CancellationToken.None));

        var (mime, bytes) = Assert.Single(saved);
        Assert.Equal(StationScenes.MimeType, mime);
        Assert.Equal(SceneBytes("underwater"), bytes);
    }

    [Fact]
    public void The_scenes_route_serves_a_known_scene_and_nothing_else()
    {
        var controller = WebRoute.Controller(() => new PluginConfiguration());

        var file = Assert.IsType<FileStreamResult>(controller.Scene("lounge"));
        Assert.Equal(StationScenes.MimeType, file.ContentType);
        using (var copy = new MemoryStream())
        {
            file.FileStream.CopyTo(copy);
            Assert.Equal(SceneBytes("lounge"), copy.ToArray());
        }

        Assert.IsType<NotFoundResult>(WebRoute.Controller(() => new PluginConfiguration()).Scene("../logo"));
        Assert.NotNull(typeof(JellywaveWebController).GetMethod(nameof(JellywaveWebController.Scene))!.GetCustomAttribute<AllowAnonymousAttribute>());
    }

    /// <summary>One SUB/WAVE station; its track has art only while <see cref="HasArt"/> is set.</summary>
    private sealed class StationStub : HttpMessageHandler
    {
        public bool HasArt { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/cover/cov1" && HasArt)
            {
                var image = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ImageFixtures.For("image/png")) };
                image.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                return Task.FromResult(image);
            }

            var body = path == "/api/now-playing"
                ? """{"nowPlaying":{"artist":"Artist A","title":"Song A","subsonic_id":"cov1"},"streamOnline":true}"""
                : null;
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class StubFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public StubFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    [Fact]
    public async Task A_sub_wave_track_without_art_shows_the_station_s_scene_and_a_cover_replaces_it_and_back()
    {
        const string Station = "SUB/WAVE";
        var library = FakeLibrary.Create();
        var channel = new Channel { Id = library.IdFor("Channel " + Station, typeof(Channel)), Name = Station };
        library.Items[channel.Id] = channel;
        var item = new Audio { ExternalId = "live" };
        library.ListedItems.Add(item);
        var saved = new List<(string Mime, byte[] Bytes)>();
        async Task Save(BaseItem target, Stream stream, string mime, CancellationToken ct)
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, ct);
            saved.Add((mime, copy.ToArray()));
            target.SetImagePath(ImageType.Primary, "http://saved.example/" + saved.Count);
        }

        var station = new StationStub();
        var client = new StationClient(new StubFactory(station));
        var config = new PluginConfiguration { LibraryName = Station, Stations = { new StationDefinition { Id = "live", BaseUrl = "http://station-a.example", LogoScene = "crates" } } };
        var poller = new NowPlayingService(
            client,
            new NowPlayingState(),
            new LiveItemArtwork(client, Save, NullLogger<LiveItemArtwork>.Instance),
            new StationLogos(client, Save, NullLogger<StationLogos>.Instance, TimeProvider.System),
            new LiveItemFinder(library.Manager, () => new List<IChannel>(), NullLogger<LiveItemFinder>.Instance),
            new PollerHealth(),
            new ScheduleCache(client),
            library.Manager,
            null!,
            NullLogger<NowPlayingService>.Instance,
            () => config);

        await poller.PollOnceAsync(CancellationToken.None);   // no art: the station's scene
        await poller.PollOnceAsync(CancellationToken.None);   // still no art: nothing saved again
        Assert.Single(saved);
        Assert.Equal(StationScenes.MimeType, saved[0].Mime);
        Assert.Equal(SceneBytes("crates"), saved[0].Bytes);

        station.HasArt = true;
        config.Stations[0].BaseUrl = "http://station-b.example";   // a new origin: the cover is asked for at once
        await poller.PollOnceAsync(CancellationToken.None);
        Assert.Equal("image/png", saved[^1].Mime);

        station.HasArt = false;
        config.Stations[0].BaseUrl = "http://station-c.example";   // a new origin without art: back to the scene
        await poller.PollOnceAsync(CancellationToken.None);
        Assert.Equal(StationScenes.MimeType, saved[^1].Mime);
        Assert.Equal(SceneBytes("crates"), saved[^1].Bytes);
        Assert.Equal(3, saved.Count);
    }

    /// <summary>A SUB/WAVE station without track art whose logo link answers with <see cref="Logo"/> (null: 404).</summary>
    private sealed class LinkStation : HttpMessageHandler
    {
        public const string LogoUrl = "https://img.example/station.png";

        public byte[]? Logo { get; set; } = ImageFixtures.Png(64, 64);

        public int LogoRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsoluteUri == LogoUrl)
            {
                LogoRequests++;
                if (Logo is null)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                }

                var image = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Logo) };
                image.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                return Task.FromResult(image);
            }

            var body = request.RequestUri.AbsolutePath == "/api/now-playing"
                ? """{"nowPlaying":{"artist":"Artist A","title":"Song A","subsonic_id":"cov1"},"streamOnline":true}"""
                : null;
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    /// <summary>The poller over one SUB/WAVE station with a logo link (card P2a, RA R2).</summary>
    private sealed class LinkServer
    {
        public LinkServer()
        {
            var channel = new Channel { Id = Library.IdFor("Channel SUB/WAVE", typeof(Channel)), Name = "SUB/WAVE" };
            Library.Items[channel.Id] = channel;
            Library.ListedItems.Add(Item);
            var client = new StationClient(new StubFactory(Station));
            Poller = new NowPlayingService(
                client,
                new NowPlayingState(),
                new LiveItemArtwork(client, SaveAsync, NullLogger<LiveItemArtwork>.Instance),
                new StationLogos(client, SaveAsync, NullLogger<StationLogos>.Instance, TimeProvider.System),
                new LiveItemFinder(Library.Manager, () => new List<IChannel>(), NullLogger<LiveItemFinder>.Instance),
                new PollerHealth(),
                new ScheduleCache(client),
                Library.Manager,
                null!,
                NullLogger<NowPlayingService>.Instance,
                () => Config);
        }

        public FakeLibrary Library { get; } = FakeLibrary.Create();

        public LinkStation Station { get; } = new();

        public Audio Item { get; } = new() { ExternalId = "live" };

        public PluginConfiguration Config { get; } = new()
        {
            LibraryName = "SUB/WAVE",
            Stations = { new StationDefinition { Id = "live", BaseUrl = "http://station-a.example", LogoUrl = LinkStation.LogoUrl, LogoScene = "transistor" } }
        };

        public NowPlayingService Poller { get; }

        public List<(string Mime, byte[] Bytes)> Saved { get; } = new();

        public bool SaveThrows { get; set; }

        public Task PollAsync() => Poller.PollOnceAsync(CancellationToken.None);

        public int ItemReads() => Library.Queries.Count(q => q.ExternalId == "live");

        private async Task SaveAsync(BaseItem target, Stream stream, string mime, CancellationToken ct)
        {
            if (SaveThrows)
            {
                throw new IOException("disk full");
            }

            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, ct);
            Saved.Add((mime, copy.ToArray()));
            target.SetImagePath(ImageType.Primary, "http://saved.example/" + Saved.Count);
        }
    }

    [Fact]
    public async Task A_sub_wave_station_s_logo_link_is_its_picture_and_the_item_is_read_again_after_the_download()
    {
        var server = new LinkServer();

        await server.PollAsync();

        var (mime, bytes) = Assert.Single(server.Saved);
        Assert.Equal(ImageSniffer.Png, mime);
        Assert.Equal(server.Station.Logo, bytes);
        Assert.Equal(1, server.Station.LogoRequests);

        // RA R1: after a download the item is read again before it is written, as a plain stream's. Control: the same poll
        // with a link that fails downloads nothing to save, so it reads the item once less.
        var control = new LinkServer();
        control.Station.Logo = null;
        await control.PollAsync();
        Assert.Equal(control.ItemReads() + 1, server.ItemReads());
    }

    [Fact]
    public async Task A_sub_wave_station_s_failing_logo_link_shows_its_scene()
    {
        var server = new LinkServer();
        server.Station.Logo = null;

        await server.PollAsync();

        var (mime, bytes) = Assert.Single(server.Saved);
        Assert.Equal(StationScenes.MimeType, mime);
        Assert.Equal(SceneBytes("transistor"), bytes);
    }

    [Fact]
    public async Task A_sub_wave_logo_whose_save_failed_is_not_downloaded_again_every_poll()
    {
        var server = new LinkServer();
        server.SaveThrows = true;
        await server.PollAsync();
        Assert.Equal(1, server.Station.LogoRequests);

        server.SaveThrows = false;
        await server.PollAsync();

        Assert.Equal(1, server.Station.LogoRequests);   // the failed logo waits FailedLogoRetry; the scene shows meanwhile
        Assert.Equal(StationScenes.MimeType, Assert.Single(server.Saved).Mime);
    }
}
