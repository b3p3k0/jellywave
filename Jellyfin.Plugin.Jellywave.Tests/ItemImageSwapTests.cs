using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Configuration;
using Jellyfin.Plugin.Jellywave.Services;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// Card C4: Jellyfin's ImageSaver deletes an item's old picture file as soon as a picture of another type is written,
/// while the database still points at the old file until the item is saved. <see cref="ItemImageSwap"/> keeps the old
/// file until the item is saved, then deletes it. The fake save behaves like ImageSaver: it writes poster.&lt;ext&gt;,
/// points the item at it, and deletes the item's current file when that path differs.
/// </summary>
public sealed class ItemImageSwapTests : IDisposable
{
    private const string Station = "SUB/WAVE";
    private const string Host = "station-a.example";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jellywave-swap-" + Guid.NewGuid().ToString("N"));

    public ItemImageSwapTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Poster(string extension) => Path.Combine(_folder, "poster." + extension);

    /// <summary>Jellyfin 12.4's ImageSaver.SaveImage, as far as files go.</summary>
    private sealed class ImageSaverLike
    {
        private readonly string _folder;

        public ImageSaverLike(string folder) => _folder = folder;

        public Exception? Fails { get; set; }

        public int Saves { get; private set; }

        public async Task SaveAsync(BaseItem item, Stream stream, string mime, CancellationToken cancellationToken)
        {
            if (Fails is not null)
            {
                throw Fails;
            }

            Saves++;
            var path = Path.Combine(_folder, "poster." + (mime == "image/png" ? "png" : "jpg"));
            var current = item.GetImageInfo(ImageType.Primary, 0);
            var file = File.Create(path);
            await using (file.ConfigureAwait(false))
            {
                await stream.CopyToAsync(file, cancellationToken);
            }

            // SetImagePath: the existing Primary entry takes the new path, or a new entry is added.
            if (current is null)
            {
                item.AddImage(new ItemImageInfo { Path = path, Type = ImageType.Primary });
            }
            else
            {
                item.ImageInfos = item.ImageInfos.Select(i => i == current ? new ItemImageInfo { Path = path, Type = ImageType.Primary } : i).ToArray();
            }

            if (current is { IsLocalFile: true } && !string.Equals(current.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(current.Path);
            }
        }
    }

    private Audio ItemShowing(string extension)
    {
        File.WriteAllBytes(Poster(extension), [1, 2, 3]);
        return new Audio { ExternalId = "live", ImageInfos = [new ItemImageInfo { Path = Poster(extension), Type = ImageType.Primary }] };
    }

    private static MemoryStream Bytes() => new([9, 9, 9]);

    [Fact]
    public async Task A_type_change_keeps_the_old_file_until_the_item_is_saved()
    {
        var saver = new ImageSaverLike(_folder);
        var swap = new ItemImageSwap(saver.SaveAsync, NullLogger<ItemImageSwap>.Instance);
        var item = ItemShowing("png");

        await swap.SaveAsync(item, Bytes(), "image/jpeg", CancellationToken.None);

        Assert.True(File.Exists(Poster("png")), "the database still points here until the item is saved");
        Assert.True(File.Exists(Poster("jpg")));
        Assert.Equal(Poster("jpg"), item.GetImageInfo(ImageType.Primary, 0)!.Path);

        swap.DeleteReplaced(item);

        Assert.False(File.Exists(Poster("png")));
        Assert.True(File.Exists(Poster("jpg")));
    }

    [Fact]
    public async Task The_same_type_deletes_nothing()
    {
        var saver = new ImageSaverLike(_folder);
        var swap = new ItemImageSwap(saver.SaveAsync, NullLogger<ItemImageSwap>.Instance);
        var item = ItemShowing("jpg");

        await swap.SaveAsync(item, Bytes(), "image/jpeg", CancellationToken.None);
        swap.DeleteReplaced(item);

        Assert.True(File.Exists(Poster("jpg")));
        Assert.Equal([9, 9, 9], await File.ReadAllBytesAsync(Poster("jpg")));
    }

    [Fact]
    public async Task A_failed_save_puts_the_picture_back_and_removes_nothing()
    {
        var saver = new ImageSaverLike(_folder) { Fails = new IOException("disk full") };
        var swap = new ItemImageSwap(saver.SaveAsync, NullLogger<ItemImageSwap>.Instance);
        var item = ItemShowing("png");

        await Assert.ThrowsAsync<IOException>(() => swap.SaveAsync(item, Bytes(), "image/jpeg", CancellationToken.None));
        swap.DeleteReplaced(item);

        Assert.Equal(Poster("png"), item.GetImageInfo(ImageType.Primary, 0)!.Path);
        Assert.True(File.Exists(Poster("png")));
    }

    [Fact]
    public async Task Without_DeleteReplaced_the_old_file_stays()
    {
        // The item's own save failed: the database still points at the old file, so it must still exist.
        var saver = new ImageSaverLike(_folder);
        var swap = new ItemImageSwap(saver.SaveAsync, NullLogger<ItemImageSwap>.Instance);
        var item = ItemShowing("png");

        await swap.SaveAsync(item, Bytes(), "image/jpeg", CancellationToken.None);

        Assert.True(File.Exists(Poster("png")));
    }

    [Fact]
    public async Task Two_saves_in_one_update_leave_only_the_final_file()
    {
        // A plain stream's cover, then its logo, before one item save.
        var saver = new ImageSaverLike(_folder);
        var swap = new ItemImageSwap(saver.SaveAsync, NullLogger<ItemImageSwap>.Instance);
        var item = ItemShowing("png");

        await swap.SaveAsync(item, Bytes(), "image/jpeg", CancellationToken.None);
        await swap.SaveAsync(item, Bytes(), "image/png", CancellationToken.None);
        Assert.True(File.Exists(Poster("png")));
        Assert.True(File.Exists(Poster("jpg")));

        swap.DeleteReplaced(item);

        Assert.True(File.Exists(Poster("png")));
        Assert.False(File.Exists(Poster("jpg")));
    }

    [Fact]
    public async Task A_replaced_file_outside_the_pictures_folder_is_never_deleted()
    {
        var elsewhere = Path.Combine(_folder, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        var outside = Path.Combine(elsewhere, "poster.png");
        File.WriteAllBytes(outside, [1]);
        var saver = new ImageSaverLike(_folder);
        var swap = new ItemImageSwap(saver.SaveAsync, NullLogger<ItemImageSwap>.Instance);
        var item = new Audio { ImageInfos = [new ItemImageInfo { Path = outside, Type = ImageType.Primary }] };

        await swap.SaveAsync(item, Bytes(), "image/jpeg", CancellationToken.None);
        swap.DeleteReplaced(item);

        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task DeleteReplaced_forgets_what_it_deleted()
    {
        var saver = new ImageSaverLike(_folder);
        var swap = new ItemImageSwap(saver.SaveAsync, NullLogger<ItemImageSwap>.Instance);
        var item = ItemShowing("png");
        await swap.SaveAsync(item, Bytes(), "image/jpeg", CancellationToken.None);
        swap.DeleteReplaced(item);

        File.WriteAllBytes(Poster("png"), [1]);   // not ours any more: a later delete must not touch it
        swap.DeleteReplaced(item);

        Assert.True(File.Exists(Poster("png")));
    }

    [Theory]
    [InlineData(typeof(NowPlayingService))]
    [InlineData(typeof(LiveItemArtwork))]
    [InlineData(typeof(StationLogos))]
    [InlineData(typeof(StreamCovers))]
    public void The_swap_reaches_every_picture_saver_through_the_real_registration(Type consumer)
    {
        var services = new ServiceCollection();
        new PluginServiceRegistrator().RegisterServices(services, null!);   // the application host is not used

        // The constructor DI can build: LiveItemArtwork also has a public one taking a save delegate (tests).
        var parameters = consumer.GetConstructors()
            .Single(c => c.IsPublic && c.GetParameters().All(p => !typeof(Delegate).IsAssignableFrom(p.ParameterType)))
            .GetParameters().Select(p => p.ParameterType).ToArray();
        Assert.Contains(typeof(ItemImageSwap), parameters);
        Assert.Contains(services, d => d.ServiceType == typeof(ItemImageSwap) && d.Lifetime == ServiceLifetime.Singleton);
        Assert.All(parameters.Where(t => t.Assembly == typeof(Plugin).Assembly), t => Assert.Contains(services, d => d.ServiceType == t));
    }

    /// <summary>One SUB/WAVE station whose track has JPEG art; the item shows a PNG today.</summary>
    private sealed class StationStub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/cover/cov1")
            {
                var image = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ImageFixtures.For("image/jpeg")) };
                image.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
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
    public async Task Through_the_poller_a_plain_stream_s_old_file_exists_when_the_item_is_saved_and_goes_after()
    {
        // A plain stream without a logo URL gets its Finn scene (JPEG) while its item still shows a PNG (the old wave): a
        // type change on the plain-stream path (RA R1: the delete after that path's UpdateItemAsync).
        var library = FakeLibrary.Create();
        var channel = new Channel { Id = library.IdFor("Channel " + Station, typeof(Channel)), Name = Station };
        library.Items[channel.Id] = channel;
        File.WriteAllBytes(Poster("png"), [1, 2, 3]);
        var item = new Audio { ExternalId = "plain", ImageInfos = [new ItemImageInfo { Path = Poster("png"), Type = ImageType.Primary }] };
        library.ListedItems.Add(item);
        var existedAtSave = new List<bool>();
        library.OnUpdate = _ => existedAtSave.Add(File.Exists(Poster("png")));
        var saver = new ImageSaverLike(_folder);
        var swap = new ItemImageSwap(saver.SaveAsync, NullLogger<ItemImageSwap>.Instance);
        var client = new StationClient(new StubFactory(new StationStub()));
        var config = new PluginConfiguration
        {
            LibraryName = Station,
            Stations = { new StationDefinition { Id = "plain", Name = "Plain", Kind = StationKind.Stream, StreamUrl = "https://stream.example/a.mp3" } }
        };
        var poller = new NowPlayingService(
            client,
            new NowPlayingState(),
            new LiveItemArtwork(client, swap.SaveAsync, NullLogger<LiveItemArtwork>.Instance),
            new StationLogos(client, swap.SaveAsync, NullLogger<StationLogos>.Instance, TimeProvider.System),
            new LiveItemFinder(library.Manager, () => new List<IChannel>(), NullLogger<LiveItemFinder>.Instance),
            new PollerHealth(),
            new ScheduleCache(client),
            library.Manager,
            null!,
            NullLogger<NowPlayingService>.Instance,
            () => config,
            TimeProvider.System,
            StationDemand.EveryStation(),
            images: swap);

        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal(1, saver.Saves);
        Assert.Equal([true], existedAtSave);
        Assert.False(File.Exists(Poster("png")));
        Assert.True(File.Exists(Poster("jpg")));
    }

    [Fact]
    public async Task Through_the_poller_the_old_file_exists_when_the_item_is_saved_and_goes_after()
    {
        var library = FakeLibrary.Create();
        var channel = new Channel { Id = library.IdFor("Channel " + Station, typeof(Channel)), Name = Station };
        library.Items[channel.Id] = channel;
        var item = ItemShowing("png");
        library.ListedItems.Add(item);
        var existedAtSave = new List<bool>();
        library.OnUpdate = _ => existedAtSave.Add(File.Exists(Poster("png")));
        var saver = new ImageSaverLike(_folder);
        var swap = new ItemImageSwap(saver.SaveAsync, NullLogger<ItemImageSwap>.Instance);
        var client = new StationClient(new StubFactory(new StationStub()));
        var config = new PluginConfiguration { LibraryName = Station, Stations = { new StationDefinition { Id = "live", BaseUrl = "http://" + Host } } };
        var poller = new NowPlayingService(
            client,
            new NowPlayingState(),
            new LiveItemArtwork(client, swap.SaveAsync, NullLogger<LiveItemArtwork>.Instance),
            new StationLogos(client, swap.SaveAsync, NullLogger<StationLogos>.Instance, TimeProvider.System),
            new LiveItemFinder(library.Manager, () => new List<IChannel>(), NullLogger<LiveItemFinder>.Instance),
            new PollerHealth(),
            new ScheduleCache(client),
            library.Manager,
            null!,
            NullLogger<NowPlayingService>.Instance,
            () => config,
            TimeProvider.System,
            StationDemand.EveryStation(),
            images: swap);

        await poller.PollOnceAsync(CancellationToken.None);

        Assert.Equal(1, saver.Saves);
        Assert.Equal([true], existedAtSave);
        Assert.False(File.Exists(Poster("png")));
        Assert.True(File.Exists(Poster("jpg")));
        Assert.Equal(Poster("jpg"), item.GetImageInfo(ImageType.Primary, 0)!.Path);
    }
}
