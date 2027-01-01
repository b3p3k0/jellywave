using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// PR #13 follow-up: a cover address a plain stream names (<c>StreamUrl</c>) may only reach a public internet address. The
/// ranges, the real registration against a loopback socket (refused before a connection; the logo client, as a control,
/// does connect), and <see cref="StreamCovers"/> asking for the guarded client.
/// </summary>
public sealed class PublicAddressGuardTests : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();

    public PublicAddressGuardTests() => _listener.Start();

    private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _stop.Dispose();
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.254")]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("169.254.169.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.0.0.8")]
    [InlineData("192.0.2.1")]
    [InlineData("192.168.1.1")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.255")]
    [InlineData("198.51.100.7")]
    [InlineData("203.0.113.9")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.250")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("::127.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:192.168.0.10")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::10.0.0.1")]
    [InlineData("64:ff9b::7f00:1")]
    [InlineData("2002:c0a8:0101::1")]
    [InlineData("2002:7f00:0001::1")]
    [InlineData("2001::1")]
    [InlineData("2001:db8::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [InlineData("100::1")]
    public void Non_public_addresses_are_refused(string address)
        => Assert.False(PublicAddresses.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("8.8.8.8")]
    [InlineData("9.255.255.255")]
    [InlineData("11.0.0.1")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("169.253.1.1")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.1")]
    [InlineData("192.0.1.1")]
    [InlineData("192.167.1.1")]
    [InlineData("192.169.1.1")]
    [InlineData("198.17.255.255")]
    [InlineData("198.20.0.1")]
    [InlineData("223.255.255.254")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("64:ff9b::808:808")]
    [InlineData("2002:0808:0808::1")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2a00:1450:4001:80b::200e")]
    public void Public_addresses_are_allowed(string address)
        => Assert.True(PublicAddresses.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public void Allowed_keeps_the_public_addresses_in_their_order()
    {
        var resolved = new[] { "10.0.0.5", "8.8.4.4", "::1", "2606:4700::1", "1.1.1.1" }.Select(IPAddress.Parse);

        var allowed = PublicAddresses.Allowed(resolved, Array.Empty<IPNetwork>());

        Assert.Equal(new[] { "8.8.4.4", "2606:4700::1", "1.1.1.1" }, allowed.Select(a => a.ToString()));
    }

    [Theory]
    [InlineData("2a00:1450:4001:80b::1", 64, "2a00:1450:4001:80b::")]
    [InlineData("192.168.1.20", 24, "192.168.1.0")]
    [InlineData("8.8.8.8", 20, "8.8.0.0")]
    [InlineData("::ffff:8.8.8.8", 24, "8.8.8.0")]
    public void A_network_is_its_interface_address_without_the_host_bits(string address, int prefix, string expected)
    {
        var network = PublicAddresses.Network(IPAddress.Parse(address), prefix);

        Assert.Equal(IPAddress.Parse(expected), network.BaseAddress);
        Assert.Equal(prefix, network.PrefixLength);
    }

    [Fact]
    public void Addresses_on_the_servers_own_networks_are_refused_even_when_public()
    {
        // An IPv6 LAN: every device, the router included, has a global address in the server's /64. A server with a
        // public IPv4 address on an interface: its neighbours are public too.
        var local = new[]
        {
            PublicAddresses.Network(IPAddress.Parse("2a00:1450:4001:80b::42"), 64),
            PublicAddresses.Network(IPAddress.Parse("8.8.8.42"), 24)
        };
        var resolved = new[] { "2a00:1450:4001:80b::1", "8.8.8.8", "::ffff:8.8.8.9", "2a00:1450:4001:80c::1", "8.8.9.8" }
            .Select(IPAddress.Parse);

        var allowed = PublicAddresses.Allowed(resolved, local);

        Assert.Equal(new[] { "2a00:1450:4001:80c::1", "8.8.9.8" }, allowed.Select(a => a.ToString()));
    }

    [Fact]
    public void The_local_networks_include_loopback()
        => Assert.Contains(PublicAddresses.LocalNetworks(), n => n.Contains(IPAddress.Loopback));

    [Fact]
    public void The_registered_cover_handler_uses_the_guard_no_proxy_and_no_redirect()
    {
        var services = new ServiceCollection();
        new PluginServiceRegistrator().RegisterServices(services, null!);
        services.AddSingleton(NetworkManagerStub.Create(_ => false));   // Jellyfin's host provides it (card B1)
        var factory = services.BuildServiceProvider().GetRequiredService<IHttpMessageHandlerFactory>();

        var guarded = Primary(factory.CreateHandler(StationClient.PublicOnlyHttpClientName));
        var station = Primary(factory.CreateHandler(StationClient.HttpClientName));

        Assert.False(guarded.UseProxy);
        Assert.False(guarded.AllowAutoRedirect);
        Assert.Equal(0, guarded.MaxResponseDrainSize);
        Assert.NotNull(guarded.ConnectCallback);
        Assert.Null(station.ConnectCallback);   // the admin's addresses (logos, stations) keep the plain client
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("[::1]")]
    [InlineData("[::ffff:127.0.0.1]")]
    public async Task The_registered_cover_client_refuses_a_loopback_host_without_connecting(string host)
    {
        var url = new Uri("http://" + host + ":" + Port + "/cover.png");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Client().GetStreamCoverAsync(url, CancellationToken.None));

        Assert.Contains(PublicAddresses.RefusedMessage, Messages(ex), StringComparison.Ordinal);
        Assert.False(_listener.Pending());
    }

    [Fact]
    public async Task The_registered_logo_client_still_connects_to_the_same_address()
    {
        // The control: the address an admin chose (a logo) is not guarded, so the loopback listener above is reachable.
        var served = ServeNotFoundOnceAsync();

        var image = await Client().GetLogoAsync(new Uri("http://127.0.0.1:" + Port + "/logo.png"), CancellationToken.None);

        Assert.Null(image);
        Assert.True(await served.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Stream_covers_ask_for_the_guarded_client()
    {
        var factory = new RecordingFactory(new HttpRequestException(PublicAddresses.RefusedMessage));
        var covers = new StreamCovers(new StationClient(factory), (_, _, _, _) => Task.CompletedTask, NullLogger<StreamCovers>.Instance, TimeProvider.System);

        var prepared = await covers.PrepareAsync("s1", "http://covers.example/a.jpg", false, CancellationToken.None);

        Assert.Null(prepared);
        Assert.Equal(new[] { StationClient.PublicOnlyHttpClientName }, factory.Names);
    }

    private static StationClient Client()
    {
        var services = new ServiceCollection();
        new PluginServiceRegistrator().RegisterServices(services, null!);   // the application host is not used
        services.AddSingleton(NetworkManagerStub.Create(_ => false));   // Jellyfin's host provides it (card B1)
        return new StationClient(services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>());
    }

    private static SocketsHttpHandler Primary(HttpMessageHandler handler)
    {
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler!;
        }

        return Assert.IsType<SocketsHttpHandler>(handler);
    }

    private static string Messages(Exception ex)
    {
        var text = new StringBuilder();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            text.Append(e.Message).Append('\n');
        }

        return text.ToString();
    }

    private Task<bool> ServeNotFoundOnceAsync()
        => Task.Run(async () =>
        {
            using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
            var stream = client.GetStream();
            var buffer = new byte[4096];
            var request = new StringBuilder();
            while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                {
                    break;
                }

                request.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            var answer = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(answer, _stop.Token);
            return true;
        });

    private sealed class RecordingFactory : IHttpClientFactory
    {
        private readonly Exception _failure;

        public RecordingFactory(Exception failure) => _failure = failure;

        public List<string> Names { get; } = new();

        public HttpClient CreateClient(string name)
        {
            Names.Add(name);
            return new HttpClient(new Failing(_failure));
        }
    }

    private sealed class Failing : HttpMessageHandler
    {
        private readonly Exception _failure;

        public Failing(Exception failure) => _failure = failure;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromException<HttpResponseMessage>(_failure);
    }
}
