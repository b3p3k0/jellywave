using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// Cover art a plain stream names in <c>StreamUrl</c>: parsed from the metadata, downloaded under the image rules (no
/// redirect followed, sniffed), saved once per URL.
/// </summary>
public class StreamCoversTests
{
    private const string Cover = "https://img.example/covers/1.jpg?ref=a&type=music";

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Server : HttpMessageHandler
    {
        public HashSet<string> Images { get; } = new() { Cover };

        public List<string> Seen { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Seen.Add(url);
            if (!Images.Contains(url))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ImageFixtures.For("image/jpeg")) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return Task.FromResult(response);
        }
    }

    private sealed class Factory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public Factory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class Harness
    {
        public Harness()
        {
            Covers = new StreamCovers(new StationClient(new Factory(Server)), Save, NullLogger<StreamCovers>.Instance, Clock);
        }

        public Server Server { get; } = new();

        public ManualClock Clock { get; } = new();

        public Audio Item { get; } = new();

        public List<string> Saved { get; } = new();

        public StreamCovers Covers { get; }

        public async Task<(bool HasCover, bool Saved)> ReconcileAsync(string? url)
        {
            var prepared = await Covers.PrepareAsync("plain", url, Item.HasImage(ImageType.Primary), CancellationToken.None);
            return (prepared is not null, prepared is not null && await Covers.ApplyAsync(Item, prepared, CancellationToken.None));
        }

        private Task Save(BaseItem item, Stream stream, string mime, CancellationToken cancellationToken)
        {
            Saved.Add(mime);
            item.SetImagePath(ImageType.Primary, "http://saved.example/" + Saved.Count);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Over_the_poll_budget_a_cover_waits_and_the_item_keeps_its_image()
    {
        var h = new Harness();
        var urls = new[] { "https://img.example/a.jpg", "https://img.example/b.jpg", "https://img.example/c.jpg" };
        h.Server.Images.UnionWith(urls);
        h.Covers.BeginPoll();

        var first = await h.Covers.PrepareAsync("a", urls[0], true, CancellationToken.None);
        var second = await h.Covers.PrepareAsync("b", urls[1], true, CancellationToken.None);
        var overWithImage = await h.Covers.PrepareAsync("c", urls[2], true, CancellationToken.None);
        var overWithoutImage = await h.Covers.PrepareAsync("c", urls[2], false, CancellationToken.None);

        Assert.Equal(StreamCovers.MaxDownloadsPerPoll, h.Server.Seen.Count);
        Assert.NotNull(first?.Image);
        Assert.NotNull(second?.Image);
        Assert.NotNull(overWithImage);
        Assert.Null(overWithImage!.Image);   // keeps what the item shows
        Assert.Null(overWithoutImage);      // the logo path

        h.Covers.BeginPoll();
        Assert.NotNull((await h.Covers.PrepareAsync("c", urls[2], true, CancellationToken.None))?.Image);
    }

    [Fact]
    public async Task A_cover_whose_save_failed_waits_before_it_is_downloaded_again()
    {
        var h = new Harness();
        h.Covers.BeginPoll();
        var prepared = await h.Covers.PrepareAsync("plain", Cover, false, CancellationToken.None);
        h.Covers.SaveFailed(prepared!);

        h.Covers.BeginPoll();
        Assert.Null(await h.Covers.PrepareAsync("plain", Cover, false, CancellationToken.None));
        Assert.Single(h.Server.Seen);

        h.Clock.Now += StreamCovers.FailedCoverRetry + TimeSpan.FromSeconds(1);
        Assert.NotNull((await h.Covers.PrepareAsync("plain", Cover, false, CancellationToken.None))?.Image);
        Assert.Equal(2, h.Server.Seen.Count);
    }

    [Fact]
    public void A_failed_sample_keeps_the_last_cover_address()
    {
        var titles = new StationTitles();
        var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

        titles.Record("plain", StationTitles.StateTitle, "A - B", now, Cover);
        titles.Record("plain", StationTitles.StateFailing, null, now.AddSeconds(15));
        Assert.Equal(Cover, titles.CoverUrl("plain"));

        titles.Record("plain", StationTitles.StateNoTitles, null, now.AddSeconds(30));
        Assert.Null(titles.CoverUrl("plain"));
    }

    [Theory]
    [InlineData("StreamTitle='A - B';StreamUrl='https://img.example/c.jpg?a=1&b=2';", "https://img.example/c.jpg?a=1&b=2")]
    [InlineData("StreamTitle='A - B';StreamUrl='';", "")]
    [InlineData("StreamTitle='A - B';", null)]
    public void The_stream_url_field_is_read(string block, string? expected)
        => Assert.Equal(expected, IcyMetadata.StreamUrl(Encoding.UTF8.GetBytes(block)));

    [Fact]
    public async Task A_cover_is_saved_once_per_url()
    {
        var h = new Harness();

        Assert.Equal((true, true), await h.ReconcileAsync(Cover));
        Assert.Equal((true, false), await h.ReconcileAsync(Cover));

        Assert.Single(h.Server.Seen);
        Assert.Equal(new[] { "image/jpeg" }, h.Saved);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ftp://img.example/1.jpg")]
    [InlineData("https://user:pass@img.example/1.jpg")]
    [InlineData("/covers/1.jpg")]
    public async Task No_usable_url_means_no_cover_and_no_request(string? url)
    {
        var h = new Harness();

        Assert.Equal((false, false), await h.ReconcileAsync(url));
        Assert.Empty(h.Server.Seen);
    }

    [Fact]
    public async Task A_url_without_an_image_is_not_asked_for_again_for_a_while()
    {
        var h = new Harness();
        const string page = "https://station.example/";

        Assert.Equal((false, false), await h.ReconcileAsync(page));
        Assert.Equal((false, false), await h.ReconcileAsync(page));
        Assert.Single(h.Server.Seen);

        h.Clock.Now += StreamCovers.FailedCoverRetry;
        await h.ReconcileAsync(page);
        Assert.Equal(2, h.Server.Seen.Count);
    }

    [Fact]
    public async Task A_forgotten_cover_is_saved_again()
    {
        var h = new Harness();
        await h.ReconcileAsync(Cover);

        h.Covers.Forget("plain");

        Assert.Equal((true, true), await h.ReconcileAsync(Cover));
    }
}
