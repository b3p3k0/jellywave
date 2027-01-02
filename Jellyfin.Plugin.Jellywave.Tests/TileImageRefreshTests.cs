using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Channels;
using Jellyfin.Plugin.Jellywave.Configuration;
using Jellyfin.Plugin.Jellywave.Services;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// Card T1: Jellyfin keeps the tile picture it fetched when the channel was created, so the startup check replaces the
/// cached picture when, and only when, it is byte for byte the wave that v0.1.0.0 to v0.5.0.0 shipped. An admin's own
/// picture, the new tile, a remote or missing file, no entity and a name collision are all left alone.
/// </summary>
public sealed class TileImageRefreshTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jellywave-tile-" + Guid.NewGuid().ToString("N"));

    public TileImageRefreshTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static byte[] ShippedWave()
    {
        using var stream = typeof(TileImageRefreshTests).Assembly.GetManifestResourceStream("Fixtures.shipped-wave.png")!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static byte[] Tile()
    {
        using var stream = JellywaveChannel.OpenTileStream()!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    /// <summary>A server with the channel entity; its Primary picture is a local file (or none).</summary>
    private sealed class Server
    {
        public Server(string folder)
        {
            Channel = new Channel { Id = Library.IdFor("Channel Live Radio", typeof(Channel)), Name = "Live Radio" };
            Library.Items[Channel.Id] = Channel;
            PosterPath = Path.Combine(folder, "poster.png");
            Resolution = ChannelResolution.Found(Channel);
        }

        public FakeLibrary Library { get; } = FakeLibrary.Create();

        public Channel Channel { get; }

        public string PosterPath { get; }

        public ChannelResolution Resolution { get; set; }

        public List<(byte[] Bytes, string Mime)> Saved { get; } = new();

        public Exception? SaveFails { get; set; }

        public RecordingLogger<TileImageRefresh> Log { get; } = new();

        /// <summary>Gives the channel a Primary picture with these bytes, cached as Jellyfin caches it.</summary>
        public void Poster(byte[] bytes)
        {
            File.WriteAllBytes(PosterPath, bytes);
            Channel.ImageInfos = [new ItemImageInfo { Path = PosterPath, Type = ImageType.Primary }];
        }

        /// <summary>Like Jellyfin's ImageSaver for the same target: the file is overwritten in place.</summary>
        private async Task Save(BaseItem item, Stream stream, string mime, CancellationToken cancellationToken)
        {
            if (SaveFails is not null)
            {
                throw SaveFails;
            }

            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, cancellationToken);
            Saved.Add((copy.ToArray(), mime));
            await File.WriteAllBytesAsync(PosterPath, copy.ToArray(), cancellationToken);
        }

        public TileImageRefresh Refresh() => new(() => Resolution, Save, Library.Manager, Log);
    }

    [Fact]
    public void The_shipped_wave_is_pinned_by_its_hash()
    {
        Assert.Equal(TileImageRefresh.ShippedWaveSha256, Convert.ToHexStringLower(SHA256.HashData(ShippedWave())));
        Assert.Equal(TileImageRefresh.ShippedWaveLength, ShippedWave().LongLength);
    }

    [Fact]
    public async Task The_shipped_wave_is_replaced_by_the_tile_and_the_channel_saved_once()
    {
        var server = new Server(_folder);
        server.Poster(ShippedWave());

        var replaced = await server.Refresh().RunAsync(CancellationToken.None);

        Assert.True(replaced);
        var (bytes, mime) = Assert.Single(server.Saved);
        Assert.Equal(Tile(), bytes);
        Assert.Equal("image/png", mime);
        Assert.Same(server.Channel, Assert.Single(server.Library.Updated));
        Assert.Single(server.Log.Entries, e => e.Level == LogLevel.Information);
    }

    [Fact]
    public async Task A_second_run_keeps_the_new_tile()
    {
        var server = new Server(_folder);
        server.Poster(ShippedWave());
        await server.Refresh().RunAsync(CancellationToken.None);

        var replaced = await server.Refresh().RunAsync(CancellationToken.None);

        Assert.False(replaced);
        Assert.Single(server.Saved);
        Assert.Single(server.Library.Updated);
    }

    [Fact]
    public async Task An_admins_own_picture_is_kept()
    {
        var server = new Server(_folder);
        var own = ShippedWave();
        own[^1] ^= 0xFF;   // one byte off the wave: not ours
        server.Poster(own);

        var replaced = await server.Refresh().RunAsync(CancellationToken.None);

        Assert.False(replaced);
        Assert.Empty(server.Saved);
        Assert.Empty(server.Library.Updated);
        Assert.Equal(own, await File.ReadAllBytesAsync(server.PosterPath));
        Assert.DoesNotContain(server.Log.Entries, e => e.Level > LogLevel.Debug);
    }

    [Fact]
    public async Task Nothing_happens_before_Jellyfin_creates_the_channel()
    {
        var server = new Server(_folder);
        server.Poster(ShippedWave());
        server.Resolution = ChannelResolution.Missing;

        Assert.False(await server.Refresh().RunAsync(CancellationToken.None));
        Assert.Empty(server.Saved);
        Assert.Empty(server.Library.Updated);
    }

    [Fact]
    public async Task Nothing_happens_when_the_name_collides_with_another_plugins_channel()
    {
        var server = new Server(_folder);
        server.Poster(ShippedWave());
        server.Resolution = ChannelResolution.Collision("Other Radio");

        Assert.False(await server.Refresh().RunAsync(CancellationToken.None));
        Assert.Empty(server.Saved);
        Assert.Empty(server.Library.Updated);
    }

    [Fact]
    public async Task Nothing_happens_when_the_channel_has_no_picture()
    {
        var server = new Server(_folder);

        Assert.False(await server.Refresh().RunAsync(CancellationToken.None));
        Assert.Empty(server.Saved);
        Assert.Empty(server.Library.Updated);
    }

    [Fact]
    public async Task Nothing_happens_when_the_picture_file_is_missing()
    {
        var server = new Server(_folder);
        server.Poster(ShippedWave());
        File.Delete(server.PosterPath);

        Assert.False(await server.Refresh().RunAsync(CancellationToken.None));
        Assert.Empty(server.Saved);
        Assert.Empty(server.Library.Updated);
    }

    [Fact]
    public async Task Nothing_happens_when_the_picture_is_remote()
    {
        // Pins the behaviour, not the IsLocalFile branch alone: File.Exists refuses a URL as well.
        var server = new Server(_folder);
        server.Channel.ImageInfos = [new ItemImageInfo { Path = "https://images.example/tile.png", Type = ImageType.Primary }];

        Assert.False(await server.Refresh().RunAsync(CancellationToken.None));
        Assert.Empty(server.Saved);
        Assert.Empty(server.Library.Updated);
    }

    [Fact]
    public async Task A_stop_before_the_save_saves_nothing_and_leaves_the_task_as_a_cancellation()
    {
        var server = new Server(_folder);
        server.Poster(ShippedWave());
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        var task = new TileImageStartupTask(server.Refresh(), NullLogger<TileImageStartupTask>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.Refresh().RunAsync(stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.ExecuteAsync(new Progress<double>(), stop.Token));
        Assert.Empty(server.Saved);
        Assert.Empty(server.Library.Updated);
        Assert.Equal(ShippedWave(), await File.ReadAllBytesAsync(server.PosterPath));
    }

    [Fact]
    public async Task A_picture_of_another_length_is_kept()
    {
        var server = new Server(_folder);
        var own = ShippedWave().Concat(new byte[] { 0 }).ToArray();
        server.Poster(own);

        Assert.False(await server.Refresh().RunAsync(CancellationToken.None));
        Assert.Empty(server.Saved);
        Assert.Empty(server.Library.Updated);
    }

    [Fact]
    public async Task A_failed_save_is_a_warning_and_never_leaves_the_startup_task()
    {
        var server = new Server(_folder);
        server.Poster(ShippedWave());
        server.SaveFails = new IOException("disk full");
        var log = new RecordingLogger<TileImageStartupTask>();
        var task = new TileImageStartupTask(server.Refresh(), log);

        await task.ExecuteAsync(new Progress<double>(), CancellationToken.None);

        Assert.Empty(server.Library.Updated);
        Assert.Single(log.Entries, e => e.Level == LogLevel.Warning);
        Assert.Equal(ShippedWave(), await File.ReadAllBytesAsync(server.PosterPath));
    }

    [Fact]
    public void The_task_runs_hidden_at_startup_under_Jellywave()
    {
        var task = new TileImageStartupTask(new Server(_folder).Refresh(), NullLogger<TileImageStartupTask>.Instance);

        Assert.Equal("Jellywave", task.Category);
        Assert.Equal(TaskTriggerInfoType.StartupTrigger, Assert.Single(task.GetDefaultTriggers()).Type);
        Assert.True(task.IsHidden);    // not listed under Dashboard → Scheduled Tasks (HI)
        Assert.True(task.IsEnabled);   // a disabled task would never run
    }

    [Fact]
    public void The_tasks_services_are_registered()
    {
        var services = new ServiceCollection();
        new PluginServiceRegistrator().RegisterServices(services, null!);   // the application host is not used

        var pluginTypes = typeof(TileImageStartupTask).GetConstructors().Single(c => c.IsPublic).GetParameters()
            .Select(p => p.ParameterType)
            .Where(t => t.Assembly == typeof(Plugin).Assembly)
            .ToArray();
        Assert.Contains(typeof(TileImageRefresh), pluginTypes);
        Assert.All(pluginTypes, t => Assert.Contains(services, d => d.ServiceType == t && d.Lifetime == ServiceLifetime.Singleton));
    }

    [Fact]
    public async Task The_channel_serves_the_tile_a_16_by_9_png()
    {
        var channel = new JellywaveChannel(NullLogger<JellywaveChannel>.Instance, new NowPlayingState(), null!, new RenameBridge(_ => Guid.Empty), () => new PluginConfiguration());

        var response = await channel.GetChannelImage(ImageType.Primary, CancellationToken.None);

        Assert.True(response.HasImage);
        using var copy = new MemoryStream();
        await response.Stream.CopyToAsync(copy);
        var bytes = copy.ToArray();
        Assert.Equal(Tile(), bytes);
        Assert.NotEqual(ShippedWave(), bytes);
        Assert.Equal("image/png", ImageSniffer.Identify(bytes, out var width, out var height));
        Assert.Equal(16 * height, 9 * width);
    }
}
