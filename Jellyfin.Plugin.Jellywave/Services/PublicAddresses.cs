using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// The address guard for URLs a station chooses (a plain stream's <c>StreamUrl</c> cover): the connect callback of the
/// <see cref="StationClient.PublicOnlyHttpClientName"/> client resolves the host itself, keeps only public internet
/// addresses and connects to one of those, so the address checked is the address connected to (a DNS answer cannot
/// change in between). Loopback, private, shared (CGNAT), link-local (cloud metadata), documentation, benchmark,
/// multicast and reserved ranges are refused, for IPv4 and IPv6 alike; an IPv6 address that carries an IPv4 one
/// (mapped, NAT64, 6to4) is judged by that IPv4 address. So are the networks the server itself is on (each interface
/// address with its prefix): on an IPv6 LAN every device has a global address, which the range check alone would pass.
/// Card B1 adds the on-link routes (Linux), Jellyfin's "LAN networks" and the admin's block and allow lists
/// (<see cref="CoverNetworks"/>, read on each connect by <see cref="CoverAddressGuard"/>).
/// </summary>
public static class PublicAddresses
{
    /// <summary>The refusal, a fixed sentence that never repeats the host.</summary>
    public const string RefusedMessage = "The address is not a public internet address.";

    /// <summary>
    /// The shortest IPv4 on-link route that counts as a network the server is on. A VPN client installs
    /// <c>0.0.0.0/1</c> and <c>128.0.0.0/1</c> on its tunnel, with no gateway: counted, they would refuse the internet.
    /// </summary>
    public const int MinRoutePrefixV4 = 16;

    /// <summary>The shortest IPv6 on-link route that counts (a VPN may route <c>::/1</c> or <c>2000::/3</c> on-link).</summary>
    public const int MinRoutePrefixV6 = 32;

    /// <summary>The shortest network an admin may allow, so that one line cannot open every private address.</summary>
    public const int MinAllowedPrefix = 8;

    private const uint RouteUp = 0x0001;
    private const uint RouteGateway = 0x0002;
    private const uint RouteReject = 0x0200;

    /// <summary>
    /// The connect callback: resolves the request's host, connects to its first reachable allowed address.
    /// </summary>
    /// <param name="context">The connection context.</param>
    /// <param name="networks">The networks to weigh (<see cref="CoverAddressGuard.Networks"/>).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The connected stream.</returns>
    /// <exception cref="HttpRequestException">The host has no allowed address (<see cref="RefusedMessage"/>).</exception>
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CoverNetworks networks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(networks);
        var endPoint = context.DnsEndPoint;
        var resolved = IPAddress.TryParse(endPoint.Host, out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(endPoint.Host, cancellationToken).ConfigureAwait(false);
        var allowed = Allowed(resolved, networks);
        if (allowed.Count == 0)
        {
            throw new HttpRequestException(RefusedMessage);
        }

        SocketException? last = null;
        foreach (var address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, endPoint.Port, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                last = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException(last!.Message, last);
    }

    /// <summary>
    /// The public addresses among those a host resolved to, in their order, leaving out any on the server's own networks.
    /// </summary>
    /// <param name="addresses">The resolved addresses.</param>
    /// <param name="localNetworks">The networks the server is on (<see cref="LocalNetworks"/>).</param>
    /// <returns>The allowed ones.</returns>
    public static IReadOnlyList<IPAddress> Allowed(IEnumerable<IPAddress> addresses, IReadOnlyCollection<IPNetwork> localNetworks)
        => Allowed(addresses, new CoverNetworks(localNetworks, static _ => false, Array.Empty<IPNetwork>(), Array.Empty<IPNetwork>()));

    /// <summary>
    /// The allowed addresses among those a host resolved to, in their order (card B1). An address in a blocked network is
    /// refused. A public address is allowed unless it is on a detected network or in Jellyfin's LAN networks; such an
    /// address, or one in a private range (<see cref="IsOpenablePrivate"/>), is allowed only when an allowed network holds
    /// it. Loopback, link-local and the other fixed ranges are never allowed. An IPv6 address that carries an IPv4 one
    /// (mapped, NAT64, 6to4) is refused when that IPv4 address is blocked, detected or Jellyfin's LAN.
    /// </summary>
    /// <param name="addresses">The resolved addresses.</param>
    /// <param name="networks">The networks to weigh.</param>
    /// <returns>The allowed ones.</returns>
    public static IReadOnlyList<IPAddress> Allowed(IEnumerable<IPAddress> addresses, CoverNetworks networks)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        ArgumentNullException.ThrowIfNull(networks);
        return addresses.Where(a => IsAllowed(a, networks)).ToList();
    }

    /// <summary>
    /// The server's on-link routes (no gateway, up, not a reject route) at least <see cref="MinRoutePrefixV4"/> or
    /// <see cref="MinRoutePrefixV6"/> long, from the text of Linux's <c>/proc/net/route</c> and
    /// <c>/proc/net/ipv6_route</c>. A missing file (null) adds nothing; a line that does not parse is skipped.
    /// </summary>
    /// <param name="ipv4Routes">The IPv4 route table, or null.</param>
    /// <param name="ipv6Routes">The IPv6 route table, or null.</param>
    /// <returns>The networks.</returns>
    public static IReadOnlyList<IPNetwork> OnLinkRoutes(string? ipv4Routes, string? ipv6Routes)
    {
        var networks = new List<IPNetwork>();
        foreach (var fields in Lines(ipv4Routes))
        {
            // Iface Destination Gateway Flags RefCnt Use Metric Mask ...: addresses as the kernel's 32-bit value in host order.
            if (fields.Length >= 8
                && TryHex(fields[1], out var destination) && TryHex(fields[2], out var gateway) && TryHex(fields[3], out var flags)
                && TryHex(fields[7], out var mask) && gateway == 0 && OnLink(flags)
                && TryPrefix(BitConverter.GetBytes(mask), out var prefix) && prefix >= MinRoutePrefixV4)
            {
                networks.Add(Network(new IPAddress(BitConverter.GetBytes(destination)), prefix));
            }
        }

        foreach (var fields in Lines(ipv6Routes))
        {
            // Destination, its length, source, its length, next hop, metric, refcount, use, flags, interface.
            if (fields.Length >= 10
                && TryAddressHex(fields[0], out var destination)
                && int.TryParse(fields[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var length)
                && TryAddressHex(fields[4], out var nextHop) && nextHop.AsSpan().IndexOfAnyExcept((byte)0) < 0
                && TryHex(fields[8], out var flags) && OnLink(flags)
                && length >= MinRoutePrefixV6 && length <= 128)
            {
                networks.Add(Network(new IPAddress(destination), length));
            }
        }

        return networks;
    }

    /// <summary>
    /// Reads one admin network line: an IPv4 address in four decimal parts or an IPv6 address, with an optional
    /// <c>/prefix</c> (digits only); a single address is its own /32 or /128. Host bits are cleared; an IPv4-mapped IPv6
    /// address becomes its IPv4 network. Host names, zone ids (<c>%eth0</c>) and short IPv4 forms are refused.
    /// </summary>
    /// <param name="line">The line.</param>
    /// <param name="network">The network.</param>
    /// <returns>True when the line is a network.</returns>
    public static bool TryParseNetwork(string? line, out IPNetwork network)
    {
        network = default;
        var text = line?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var slash = text.IndexOf('/', StringComparison.Ordinal);
        var addressText = slash < 0 ? text : text[..slash];
        int? prefix = null;
        if (slash >= 0)
        {
            var prefixText = text[(slash + 1)..];
            if (prefixText.Length is 0 or > 3 || !prefixText.All(char.IsAsciiDigit))
            {
                return false;
            }

            prefix = int.Parse(prefixText, CultureInfo.InvariantCulture);
        }

        IPAddress? address;
        if (addressText.Contains(':', StringComparison.Ordinal))
        {
            if (addressText.AsSpan().IndexOfAny('%', '[', ']') >= 0
                || !IPAddress.TryParse(addressText, out address)
                || address.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }
        }
        else if (!TryParseIPv4(addressText, out address))
        {
            return false;
        }

        var bits = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        var length = prefix ?? bits;
        if (length > bits)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            // ::ffff:a.b.c.d/p is the IPv4 network a.b.c.d/(p - 96).
            length -= 96;
            if (length < 0)
            {
                return false;
            }
        }

        network = Network(address, length);
        return true;
    }

    /// <summary>
    /// Whether an address is in a private range an admin may allow: 10/8, 172.16/12, 192.168/16, shared 100.64/10 (CGNAT,
    /// and Tailscale's range) and unique local fc00::/7.
    /// </summary>
    /// <param name="address">The address (an IPv4-mapped one is judged as IPv4).</param>
    /// <returns>True when it is one of those.</returns>
    public static bool IsOpenablePrivate(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var a = plain.GetAddressBytes();
        return plain.AddressFamily switch
        {
            AddressFamily.InterNetwork => a[0] == 10
                || (a[0] == 172 && (a[1] & 0xF0) == 16)
                || (a[0] == 192 && a[1] == 168)
                || (a[0] == 100 && (a[1] & 0xC0) == 64),
            AddressFamily.InterNetworkV6 => (a[0] & 0xFE) == 0xFC,
            _ => false
        };
    }

    /// <summary>
    /// The networks the server is on: every address of an interface that is not down (Linux reports some tunnels as
    /// unknown), with its prefix. When the interfaces
    /// cannot be read, nothing is allowed (the cover is refused, not fetched blind).
    /// </summary>
    /// <returns>The networks.</returns>
    /// <exception cref="HttpRequestException">The interfaces could not be read.</exception>
    public static IReadOnlyCollection<IPNetwork> LocalNetworks()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(i => i.OperationalStatus != OperationalStatus.Down)
                .SelectMany(i => i.GetIPProperties().UnicastAddresses)
                .Select(u => Network(u.Address, u.PrefixLength))
                .ToList();
        }
        catch (NetworkInformationException ex)
        {
            throw new HttpRequestException(RefusedMessage, ex);
        }
    }

    /// <summary>The network an interface address is on: the address with its host bits cleared.</summary>
    /// <param name="address">The interface address.</param>
    /// <param name="prefixLength">Its prefix length.</param>
    /// <returns>The network.</returns>
    public static IPNetwork Network(IPAddress address, int prefixLength)
    {
        ArgumentNullException.ThrowIfNull(address);
        var bytes = (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).GetAddressBytes();
        var prefix = Math.Clamp(prefixLength, 0, bytes.Length * 8);
        for (var bit = prefix; bit < bytes.Length * 8; bit++)
        {
            bytes[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        }

        return new IPNetwork(new IPAddress(bytes), prefix);
    }

    /// <summary>Whether an address is a public internet address.</summary>
    /// <param name="address">The address.</param>
    /// <returns>True when a station may make the server connect to it.</returns>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsPublicV4(address.GetAddressBytes()),
            AddressFamily.InterNetworkV6 => IsPublicV6(address.GetAddressBytes()),
            _ => false
        };
    }

    private static bool IsAllowed(IPAddress address, CoverNetworks networks)
    {
        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var carried = CarriedIPv4(plain);
        if (InAny(networks.Blocked, plain, carried))
        {
            return false;
        }

        var detected = InAny(networks.Detected, plain, carried)
            || networks.IsJellyfinLan(plain)
            || (carried is not null && networks.IsJellyfinLan(carried));
        var isPublic = IsPublic(plain);
        if (isPublic && !detected)
        {
            return true;
        }

        return (isPublic || IsOpenablePrivate(plain)) && networks.AllowedNetworks.Any(n => n.Contains(plain));
    }

    private static bool InAny(IReadOnlyCollection<IPNetwork> networks, IPAddress address, IPAddress? carried)
        => networks.Any(n => n.Contains(address) || (carried is not null && n.Contains(carried)));

    // The IPv4 address a NAT64 (64:ff9b::/96) or 6to4 (2002::/16) address reaches; null for any other.
    private static IPAddress? CarriedIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return null;
        }

        var a = address.GetAddressBytes();
        if (a[0] == 0x00 && a[1] == 0x64 && a[2] == 0xFF && a[3] == 0x9B && a.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0)
        {
            return new IPAddress(a.AsSpan(12, 4));
        }

        return a[0] == 0x20 && a[1] == 0x02 ? new IPAddress(a.AsSpan(2, 4)) : null;
    }

    private static IEnumerable<string[]> Lines(string? text)
        => (text ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool TryAddressHex(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out byte[]? bytes)
    {
        bytes = text.Length == 32 && text.All(char.IsAsciiHexDigit) ? Convert.FromHexString(text) : null;
        return bytes is not null;
    }

    private static bool TryHex(string text, out uint value)
        => uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);

    private static bool OnLink(uint flags)
        => (flags & RouteUp) != 0 && (flags & (RouteGateway | RouteReject)) == 0;

    // A netmask in network byte order: its length when the one bits are contiguous from the left.
    private static bool TryPrefix(byte[] mask, out int prefix)
    {
        var value = ((uint)mask[0] << 24) | ((uint)mask[1] << 16) | ((uint)mask[2] << 8) | mask[3];
        prefix = System.Numerics.BitOperations.PopCount(value);
        return value == (prefix == 0 ? 0u : uint.MaxValue << (32 - prefix));
    }

    private static bool TryParseIPv4(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        var parts = text.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        var bytes = new byte[4];
        for (var i = 0; i < 4; i++)
        {
            if (parts[i].Length is 0 or > 3 || !parts[i].All(char.IsAsciiDigit)
                || !byte.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out bytes[i]))
            {
                return false;
            }
        }

        address = new IPAddress(bytes);
        return true;
    }

    private static bool IsPublicV4(ReadOnlySpan<byte> a)
        => !(a[0] == 0 // 0.0.0.0/8 "this network"
            || a[0] == 10 // 10.0.0.0/8 private
            || (a[0] == 100 && (a[1] & 0xC0) == 64) // 100.64.0.0/10 shared (CGNAT)
            || a[0] == 127 // 127.0.0.0/8 loopback
            || (a[0] == 169 && a[1] == 254) // 169.254.0.0/16 link-local, cloud metadata
            || (a[0] == 172 && (a[1] & 0xF0) == 16) // 172.16.0.0/12 private
            || (a[0] == 192 && a[1] == 0 && a[2] == 0) // 192.0.0.0/24 protocol assignments
            || (a[0] == 192 && a[1] == 0 && a[2] == 2) // 192.0.2.0/24 documentation
            || (a[0] == 192 && a[1] == 168) // 192.168.0.0/16 private
            || (a[0] == 198 && (a[1] & 0xFE) == 18) // 198.18.0.0/15 benchmarking
            || (a[0] == 198 && a[1] == 51 && a[2] == 100) // 198.51.100.0/24 documentation
            || (a[0] == 203 && a[1] == 0 && a[2] == 113) // 203.0.113.0/24 documentation
            || a[0] >= 224); // 224.0.0.0/4 multicast, 240.0.0.0/4 reserved, broadcast

    private static bool IsPublicV6(ReadOnlySpan<byte> a)
    {
        // ::ffff:0:0/96 IPv4-mapped and 64:ff9b::/96 NAT64: the IPv4 address decides.
        if (a[..10].IndexOfAnyExcept((byte)0) < 0 && a[10] == 0xFF && a[11] == 0xFF)
        {
            return IsPublicV4(a[12..]);
        }

        if (a[0] == 0x00 && a[1] == 0x64 && a[2] == 0xFF && a[3] == 0x9B && a[4..12].IndexOfAnyExcept((byte)0) < 0)
        {
            return IsPublicV4(a[12..]);
        }

        // Only global unicast (2000::/3) is public; that leaves out ::, ::1, ULA fc00::/7, link-local fe80::/10,
        // site-local fec0::/10, multicast ff00::/8 and the IPv4-compatible ::/96.
        if ((a[0] & 0xE0) != 0x20)
        {
            return false;
        }

        // 2002::/16 6to4: the embedded IPv4 address decides.
        if (a[0] == 0x20 && a[1] == 0x02)
        {
            return IsPublicV4(a[2..6]);
        }

        // 2001::/32 Teredo (the IPv4 address is obfuscated) and 2001:db8::/32 documentation.
        return !(a[0] == 0x20 && a[1] == 0x01 && ((a[2] == 0x00 && a[3] == 0x00) || (a[2] == 0x0D && a[3] == 0xB8)));
    }
}
