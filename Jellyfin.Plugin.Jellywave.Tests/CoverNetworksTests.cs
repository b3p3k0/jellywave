using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Net.Http;
using Jellyfin.Plugin.Jellywave.Configuration;
using Jellyfin.Plugin.Jellywave.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// Card B1 (issue #15): the cover guard also refuses the server's on-link routes (Linux) and Jellyfin's "LAN networks",
/// and the admin's block and allow lists. Block wins; allow opens detected networks and the private ranges, never
/// loopback, link-local or the other fixed ranges.
/// </summary>
public class CoverNetworksTests
{
    // /proc/net/route: little-endian hex. A VPN's two half-internet routes, a LAN, a public LAN, a gateway route, a down
    // route, a reject route, a /15 and a /16, a non-contiguous mask, the default route, a gateway without its flag.
    private const string Ipv4Routes =
        "Iface\tDestination\tGateway \tFlags\tRefCnt\tUse\tMetric\tMask\t\tMTU\tWindow\tIRTT\n"
        + "tun0\t00000000\t00000000\t0001\t0\t0\t0\t00000080\t0\t0\t0\n"
        + "tun0\t00000080\t00000000\t0001\t0\t0\t0\t00000080\t0\t0\t0\n"
        + "eth0\t0001A8C0\t00000000\t0001\t0\t0\t100\t00FFFFFF\t0\t0\t0\n"
        + "eth1\t00080808\t00000000\t0001\t0\t0\t100\t00FFFFFF\t0\t0\t0\n"
        + "eth0\t00000909\t0101A8C0\t0003\t0\t0\t100\t0000FFFF\t0\t0\t0\n"
        + "eth0\t0000000B\t00000000\t0000\t0\t0\t100\t0000FFFF\t0\t0\t0\n"
        + "eth0\t0000000C\t00000000\t0201\t0\t0\t100\t0000FFFF\t0\t0\t0\n"
        + "eth0\t0000000D\t00000000\t0001\t0\t0\t100\t0000FEFF\t0\t0\t0\n"
        + "eth0\t0000020D\t00000000\t0001\t0\t0\t100\t0000FFFF\t0\t0\t0\n"
        + "eth0\t0000000E\t00000000\t0001\t0\t0\t100\t00FF00FF\t0\t0\t0\n"
        + "eth0\t00000000\t0101A8C0\t0003\t0\t0\t100\t00000000\t0\t0\t0\n"
        + "eth0\t0000000F\t0101A8C0\t0001\t0\t0\t100\t0000FFFF\t0\t0\t0\n"
        + "not a route\n";

    // /proc/net/ipv6_route: destination, length, source, length, next hop, metric, refcount, use, flags, interface.
    private const string Zero = "00000000000000000000000000000000";
    private const string Ipv6Routes =
        "2a0014504001080b0000000000000000 40 " + Zero + " 00 " + Zero + " 00000100 00000001 00000000 00000001     eth0\n"
        + "20000000000000000000000000000000 03 " + Zero + " 00 " + Zero + " 00000400 00000001 00000000 00000001     tun0\n"
        + Zero + " 00 " + Zero + " 00 fe800000000000000000000000000001 00000400 00000001 00000000 00000003     eth0\n"
        + Zero + " 00 " + Zero + " 00 " + Zero + " ffffffff 00000001 00000000 00200200       lo\n"
        + "26064700000000000000000000000000 20 " + Zero + " 00 " + Zero + " 00000100 00000001 00000000 00000001     eth1\n"
        + "26064702000000000000000000000000 1f " + Zero + " 00 " + Zero + " 00000100 00000001 00000000 00000001     eth1\n"
        + "2a001450400100000000000000000000 30 " + Zero + " 00 fe800000000000000000000000000001 00000400 00000001 00000000 00000003     eth0\n"
        + "2a0014504001080c0000000000000000 40 " + Zero + " 00 " + Zero + " 00000100 00000001 00000000 00000000     eth0\n"
        + "2a0014504001080d0000000000000000 40 " + Zero + " 00 fe800000000000000000000000000001 00000400 00000001 00000000 00000001     eth0\n"
        + "garbage\n";

    [Fact]
    public void On_link_ipv4_routes_count_from_16_and_a_vpns_half_internet_routes_do_not()
    {
        var routes = Names(PublicAddresses.OnLinkRoutes(Ipv4Routes, null));

        Assert.Equal(new[] { "192.168.1.0/24", "8.8.8.0/24", "13.2.0.0/16" }, routes);
    }

    [Fact]
    public void On_link_ipv6_routes_count_from_32_and_a_vpns_short_route_does_not()
    {
        var routes = Names(PublicAddresses.OnLinkRoutes(null, Ipv6Routes));

        Assert.Equal(new[] { "2a00:1450:4001:80b::/64", "2606:4700::/32" }, routes);
    }

    [Fact]
    public void No_route_files_add_nothing()
    {
        Assert.Empty(PublicAddresses.OnLinkRoutes(null, null));
        Assert.Empty(PublicAddresses.OnLinkRoutes(string.Empty, "\n"));
    }

    [Fact]
    public void The_route_floors_are_16_and_32()
    {
        Assert.Equal(16, PublicAddresses.MinRoutePrefixV4);
        Assert.Equal(32, PublicAddresses.MinRoutePrefixV6);
        Assert.Equal(8, PublicAddresses.MinAllowedPrefix);
    }

    [Theory]
    [InlineData("192.168.1.50", "192.168.1.50/32")]
    [InlineData(" 10.0.0.0/8 ", "10.0.0.0/8")]
    [InlineData("192.168.1.5/24", "192.168.1.0/24")]
    [InlineData("2001:db8::/32", "2001:db8::/32")]
    [InlineData("fd12:3456::1", "fd12:3456::1/128")]
    [InlineData("::ffff:10.0.0.1", "10.0.0.1/32")]
    [InlineData("::ffff:10.0.0.0/104", "10.0.0.0/8")]
    [InlineData("0.0.0.0/0", "0.0.0.0/0")]
    public void A_network_line_is_an_address_with_an_optional_prefix(string line, string expected)
    {
        Assert.True(PublicAddresses.TryParseNetwork(line, out var network));
        Assert.Equal(expected, Name(network));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("host.example")]
    [InlineData("10.0.0.0/33")]
    [InlineData("::/129")]
    [InlineData("10.0.0.0/-1")]
    [InlineData("10.0.0.0/")]
    [InlineData("10.0.0.0/8/1")]
    [InlineData("10.0.0.0/ 8")]
    [InlineData("10.0.0.0/+8")]
    [InlineData("10.0.0")]
    [InlineData("fe80::1%eth0")]
    [InlineData("[::1]")]
    [InlineData("::ffff:10.0.0.0/95")]
    public void A_line_that_is_not_a_network_is_refused(string? line)
        => Assert.False(PublicAddresses.TryParseNetwork(line, out _));

    [Fact]
    public void Block_wins_over_allow_and_over_public()
    {
        var networks = Networks(blocked: new[] { "8.8.8.0/24" }, allowed: new[] { "8.8.8.0/24" });

        var allowed = Allowed(networks, "8.8.8.8", "::ffff:8.8.8.9", "64:ff9b::808:80a", "2002:0808:080b::1", "8.8.4.4");

        Assert.Equal(new[] { "8.8.4.4" }, allowed);
    }

    [Fact]
    public void A_nat64_or_6to4_address_reaching_a_detected_network_is_refused()
    {
        // RA R1: the carried IPv4 address is checked against the detected networks too, not only against the block list.
        var detected = new[] { PublicAddresses.Network(IPAddress.Parse("8.8.8.0"), 24) };
        var networks = new CoverNetworks(detected, _ => false, Array.Empty<IPNetwork>(), Array.Empty<IPNetwork>());

        Assert.Equal(new[] { "64:ff9b::808:408" }, Allowed(networks, "64:ff9b::808:809", "2002:0808:080a::1", "64:ff9b::808:408"));
    }

    [Fact]
    public void The_page_and_the_server_read_every_shared_network_line_alike()
    {
        // RA S2: the same lines run through the page's networkLength in configPage.test.js.
        var root = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !System.IO.File.Exists(System.IO.Path.Combine(root.FullName, "build.yaml")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var path = System.IO.Path.Combine(root.FullName, "Jellyfin.Plugin.Jellywave.Tests", "js", "networkLines.json");
        using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
        var lines = doc.RootElement.GetProperty("lines").EnumerateArray().ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, entry =>
        {
            var line = entry[0].GetString();
            int? expected = entry[1].ValueKind == System.Text.Json.JsonValueKind.Null ? null : entry[1].GetInt32();
            int? actual = PublicAddresses.TryParseNetwork(line, out var network) ? network.PrefixLength : null;
            Assert.True(expected == actual, line + ": expected " + (expected?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not a network") + ", got " + (actual?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not a network"));
        });
    }

    [Fact]
    public void A_blocked_ipv6_network_is_refused()
    {
        var networks = Networks(blocked: new[] { "2606:4700::/32" });

        Assert.Equal(new[] { "2a00:1450:4001:80b::1" }, Allowed(networks, "2606:4700::1111", "2a00:1450:4001:80b::1"));
    }

    [Fact]
    public void Jellyfins_lan_networks_are_refused()
    {
        var lan = PublicAddresses.Network(IPAddress.Parse("2a00:1450:4001::"), 48);
        var networks = new CoverNetworks(Array.Empty<IPNetwork>(), a => lan.Contains(a), Array.Empty<IPNetwork>(), Array.Empty<IPNetwork>());

        Assert.Equal(new[] { "2a00:1450:4002::1" }, Allowed(networks, "2a00:1450:4001:80b::1", "2a00:1450:4002::1"));
    }

    [Fact]
    public void Jellyfins_lan_check_sees_the_ipv4_address_in_a_mapped_or_nat64_form()
    {
        var seen = new List<string>();
        var networks = new CoverNetworks(Array.Empty<IPNetwork>(), a => { seen.Add(a.ToString()); return a.ToString() == "8.8.8.8"; }, Array.Empty<IPNetwork>(), Array.Empty<IPNetwork>());

        Assert.Empty(Allowed(networks, "::ffff:8.8.8.8", "64:ff9b::808:808"));
        Assert.Contains("8.8.8.8", seen);
    }

    [Fact]
    public void Allow_opens_a_private_host_or_network_and_nothing_next_to_it()
    {
        var networks = Networks(allowed: new[] { "192.168.1.50", "10.0.0.0/8", "fd00::/8", "100.64.0.0/10", "172.16.0.0/12" });

        var allowed = Allowed(networks, "192.168.1.50", "192.168.1.51", "10.1.2.3", "fd12::1", "fc00::1", "100.100.1.1", "172.20.0.1", "::ffff:192.168.1.50");

        Assert.Equal(new[] { "192.168.1.50", "10.1.2.3", "fd12::1", "100.100.1.1", "172.20.0.1", "::ffff:192.168.1.50" }, allowed);
    }

    [Fact]
    public void Allow_opens_a_detected_network()
    {
        var detected = new[] { PublicAddresses.Network(IPAddress.Parse("8.8.8.0"), 24) };
        var jellyfinLan = PublicAddresses.Network(IPAddress.Parse("2a00:1450:4001::"), 48);
        var networks = new CoverNetworks(
            detected,
            a => jellyfinLan.Contains(a),
            Array.Empty<IPNetwork>(),
            Parse("8.8.8.8", "2a00:1450:4001:80b::/64"));

        Assert.Equal(new[] { "8.8.8.8", "2a00:1450:4001:80b::1" }, Allowed(networks, "8.8.8.8", "8.8.8.9", "2a00:1450:4001:80b::1", "2a00:1450:4001:80c::1"));
    }

    [Theory]
    [InlineData("127.0.0.0/8", "127.0.0.1")]
    [InlineData("127.0.0.0/8", "::ffff:127.0.0.1")]
    [InlineData("::1", "::1")]
    [InlineData("169.254.0.0/16", "169.254.169.254")]
    [InlineData("fe80::/10", "fe80::1")]
    [InlineData("0.0.0.0/8", "0.1.2.3")]
    [InlineData("224.0.0.0/4", "224.0.0.1")]
    [InlineData("240.0.0.0/4", "240.0.0.1")]
    [InlineData("192.0.2.0/24", "192.0.2.1")]
    [InlineData("198.18.0.0/15", "198.18.0.1")]
    [InlineData("192.0.0.0/24", "192.0.0.8")]
    [InlineData("2001:db8::/32", "2001:db8::1")]
    [InlineData("2001::/32", "2001::1")]
    [InlineData("ff00::/8", "ff02::1")]
    [InlineData("fec0::/10", "fec0::1")]
    [InlineData("192.168.1.50", "64:ff9b::c0a8:132")]
    [InlineData("192.168.1.50", "2002:c0a8:0132::1")]
    public void Allow_never_opens_loopback_link_local_or_the_other_fixed_ranges(string allow, string address)
        => Assert.Empty(Allowed(Networks(allowed: new[] { allow }), address));

    [Fact]
    public void With_no_lists_the_guard_is_as_before()
    {
        var detected = new[] { PublicAddresses.Network(IPAddress.Parse("8.8.8.0"), 24) };
        var resolved = new[] { "10.0.0.5", "8.8.8.8", "8.8.4.4", "::1", "2606:4700::1" };

        var before = PublicAddresses.Allowed(resolved.Select(IPAddress.Parse), detected).Select(a => a.ToString());
        var now = Allowed(new CoverNetworks(detected, _ => false, Array.Empty<IPNetwork>(), Array.Empty<IPNetwork>()), resolved);

        Assert.Equal(new[] { "8.8.4.4", "2606:4700::1" }, now);
        Assert.Equal(before, now);
    }

    [Fact]
    public void The_guard_reads_the_admin_lists_and_skips_a_bad_line_or_an_allow_line_shorter_than_8()
    {
        var config = new PluginConfiguration
        {
            CoverBlockedNetworks = new Collection<string> { "8.8.8.0/24", "not a network", "0.0.0.0/1" },
            CoverAllowedNetworks = new Collection<string> { "192.168.1.50", "0.0.0.0/0", "::/0", "10.0.0.0/7", "::ffff:10.0.0.0/100", "fd00::/8", "nope" }
        };
        var guard = new CoverAddressGuard(() => config, _ => false, Array.Empty<IPNetwork>, NullLogger<CoverAddressGuard>.Instance);

        var networks = guard.Networks();

        Assert.Equal(new[] { "8.8.8.0/24", "0.0.0.0/1" }, Names(networks.Blocked));
        Assert.Equal(new[] { "192.168.1.50/32", "fd00::/8" }, Names(networks.AllowedNetworks));
    }

    [Fact]
    public void The_guard_uses_jellyfins_lan_check_and_the_detected_networks()
    {
        var detected = new[] { PublicAddresses.Network(IPAddress.Parse("8.8.8.0"), 24) };
        var guard = new CoverAddressGuard(() => null, a => a.ToString() == "1.1.1.1", () => detected, NullLogger<CoverAddressGuard>.Instance);

        var networks = guard.Networks();

        Assert.Equal(new[] { "8.8.4.4" }, Allowed(networks, "1.1.1.1", "8.8.8.8", "8.8.4.4"));
        Assert.Empty(networks.Blocked);
        Assert.Empty(networks.AllowedNetworks);
    }

    [Fact]
    public void The_detected_networks_include_loopback()
        => Assert.Contains(CoverAddressGuard.DetectedNetworks(), n => n.Contains(IPAddress.Loopback));

    [Fact]
    public void On_linux_the_detected_networks_include_the_real_on_link_routes()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var routes = PublicAddresses.OnLinkRoutes(
            System.IO.File.ReadAllText(CoverAddressGuard.Ipv4RoutesFile),
            System.IO.File.ReadAllText(CoverAddressGuard.Ipv6RoutesFile));
        var detected = CoverAddressGuard.DetectedNetworks();

        // A build machine without a LAN or container network of /16 or longer (docker --network none) has nothing to compare.
        Assert.All(routes, r => Assert.Contains(r, detected));
    }

    [Fact]
    public void The_registered_cover_handler_connects_through_the_guard_singleton()
    {
        var services = new ServiceCollection();
        new PluginServiceRegistrator().RegisterServices(services, null!);
        services.AddSingleton(NetworkManagerStub.Create(_ => false));   // Jellyfin's host provides it
        var provider = services.BuildServiceProvider();
        var guard = provider.GetRequiredService<CoverAddressGuard>();

        HttpMessageHandler handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(StationClient.PublicOnlyHttpClientName);
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler!;
        }

        var primary = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.Same(guard, primary.ConnectCallback!.Target);
    }

    [Fact]
    public void The_registered_guard_asks_jellyfins_network_manager()
    {
        var services = new ServiceCollection();
        new PluginServiceRegistrator().RegisterServices(services, null!);
        var asked = new List<string>();
        services.AddSingleton(NetworkManagerStub.Create(a => { asked.Add(a.ToString()); return a.ToString() == "8.8.8.8"; }));

        var guard = services.BuildServiceProvider().GetRequiredService<CoverAddressGuard>();

        Assert.Equal(new[] { "8.8.4.4" }, Allowed(guard.Networks(), "8.8.8.8", "8.8.4.4"));
        Assert.Contains("8.8.8.8", asked);
    }

    [Fact]
    public void The_guard_cannot_be_resolved_without_jellyfins_network_manager()
    {
        // RA S3: no silent fallback; without it the cover client cannot be built, so no cover is fetched (fail closed).
        var services = new ServiceCollection();
        new PluginServiceRegistrator().RegisterServices(services, null!);

        Assert.Throws<InvalidOperationException>(() => services.BuildServiceProvider().GetRequiredService<CoverAddressGuard>());
    }

    [Fact]
    public void The_new_lists_default_to_empty_and_round_trip()
    {
        var fresh = new PluginConfiguration();
        Assert.Empty(fresh.CoverBlockedNetworks);
        Assert.Empty(fresh.CoverAllowedNetworks);

        fresh.CoverBlockedNetworks.Add("8.8.8.0/24");
        fresh.CoverAllowedNetworks.Add("192.168.1.50");
        var copy = ConfigurationFile.Copy(fresh);

        Assert.Equal(new[] { "8.8.8.0/24" }, copy.CoverBlockedNetworks);
        Assert.Equal(new[] { "192.168.1.50" }, copy.CoverAllowedNetworks);
    }

    private static CoverNetworks Networks(string[]? blocked = null, string[]? allowed = null)
        => new(Array.Empty<IPNetwork>(), _ => false, Parse(blocked ?? Array.Empty<string>()), Parse(allowed ?? Array.Empty<string>()));

    private static IPNetwork[] Parse(params string[] lines)
        => lines.Select(l => PublicAddresses.TryParseNetwork(l, out var n) ? n : throw new ArgumentException(l)).ToArray();

    private static string[] Allowed(CoverNetworks networks, params string[] addresses)
        => PublicAddresses.Allowed(addresses.Select(IPAddress.Parse), networks).Select(a => a.ToString()).ToArray();

    private static string Name(IPNetwork n) => n.BaseAddress + "/" + n.PrefixLength;

    private static string[] Names(IEnumerable<IPNetwork> networks) => networks.Select(Name).ToArray();
}
