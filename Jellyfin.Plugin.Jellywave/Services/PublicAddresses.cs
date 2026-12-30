using System;
using System.Collections.Generic;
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
/// </summary>
public static class PublicAddresses
{
    /// <summary>The refusal, a fixed sentence that never repeats the host.</summary>
    public const string RefusedMessage = "The address is not a public internet address.";

    /// <summary>
    /// The connect callback: resolves the request's host, connects to its first reachable public address.
    /// </summary>
    /// <param name="context">The connection context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The connected stream.</returns>
    /// <exception cref="HttpRequestException">The host has no public address (<see cref="RefusedMessage"/>).</exception>
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var endPoint = context.DnsEndPoint;
        var resolved = IPAddress.TryParse(endPoint.Host, out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(endPoint.Host, cancellationToken).ConfigureAwait(false);
        var allowed = Allowed(resolved, LocalNetworks());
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
    {
        ArgumentNullException.ThrowIfNull(addresses);
        ArgumentNullException.ThrowIfNull(localNetworks);
        return addresses
            .Where(a => IsPublic(a) && !localNetworks.Any(n => n.Contains(a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a)))
            .ToList();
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
