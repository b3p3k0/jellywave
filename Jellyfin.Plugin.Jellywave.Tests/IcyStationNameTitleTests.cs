using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Services;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// Some servers put the station's own name in the first metadata block of every new connection and send the track a
/// few hundred kilobytes later, inside the connect burst. A sample must not stop at that placeholder.
/// </summary>
public class IcyStationNameTitleTests
{
    private const int MetaInt = 8192;

    private static readonly Uri Url = new("http://cdn.example/live.mp3");

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Stream _body;
        private readonly string? _name;

        public Handler(Stream body, string? name)
        {
            _body = body;
            _name = name;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(_body) };
            response.Headers.TryAddWithoutValidation("icy-metaint", "8192");
            if (_name is not null)
            {
                response.Headers.TryAddWithoutValidation("icy-name", _name);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class Factory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public Factory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class CountingBody : MemoryStream
    {
        public long Consumed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (CanSeek)
            {
                Consumed = Position;
            }

            base.Dispose(disposing);
        }
    }

    // One entry per metadata interval; null is the zero length byte ("nothing changed").
    private static CountingBody Body(params string?[] titles)
    {
        var body = new CountingBody();
        foreach (var title in titles)
        {
            body.Write(new byte[MetaInt]);
            var block = title is null ? [] : IcyMetadataTests.Block("StreamTitle='" + title + "';");
            body.WriteByte((byte)(block.Length / IcyMetadata.BlockUnit));
            body.Write(block);
        }

        body.Position = 0;
        return body;
    }

    private static Task<IcySample> Sample(Stream body, string? name)
        => new StationClient(new Factory(new Handler(body, name))).SampleIcyTitleAsync(Url, null, CancellationToken.None);

    [Fact]
    public async Task Reads_on_past_the_station_name_to_the_track()
    {
        var titles = new[] { "Radio Example" }.Concat(Enumerable.Repeat<string?>(null, 43)).Append("Artist - Title").ToArray();

        var sample = await Sample(Body(titles), "Radio Example");

        Assert.Equal("Artist - Title", sample.Title);
    }

    [Fact]
    public async Task Keeps_the_station_name_when_the_stream_ends_without_a_track()
    {
        var sample = await Sample(Body("Radio Example", null, null), "Radio Example");

        Assert.Equal("Radio Example", sample.Title);
    }

    [Fact]
    public async Task Stops_looking_for_a_track_at_the_read_cap()
    {
        var body = Body(new[] { "Radio Example" }.Concat(Enumerable.Repeat<string?>(null, 200)).ToArray());

        var sample = await Sample(body, "Radio Example");

        Assert.Equal("Radio Example", sample.Title);
        Assert.InRange(body.Consumed, IcyMetadata.StationNameReadCap, IcyMetadata.StationNameReadCap + MetaInt + 1);
    }

    [Fact]
    public async Task A_title_that_is_not_the_station_name_needs_one_block_only()
    {
        var body = Body("Artist - Title", "Later - Track");
        var first = MetaInt + 1 + IcyMetadataTests.Block("StreamTitle='Artist - Title';").Length;

        var sample = await Sample(body, "Radio Example");

        Assert.Equal("Artist - Title", sample.Title);
        Assert.Equal(first, body.Consumed);
    }
}
