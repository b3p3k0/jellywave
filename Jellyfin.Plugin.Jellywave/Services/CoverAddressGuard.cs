using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellywave.Configuration;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// The connect callback of the <see cref="StationClient.PublicOnlyHttpClientName"/> client (card B1): on each connect it
/// reads the networks the server is on (interfaces, and on Linux the on-link routes), Jellyfin's "LAN networks" check and
/// the admin's block and allow lists, and lets <see cref="PublicAddresses"/> decide.
/// </summary>
public sealed class CoverAddressGuard
{
    /// <summary>Linux's IPv4 routes.</summary>
    public const string Ipv4RoutesFile = "/proc/net/route";

    /// <summary>Linux's IPv6 routes.</summary>
    public const string Ipv6RoutesFile = "/proc/net/ipv6_route";

    private readonly Func<PluginConfiguration?> _configuration;
    private readonly Func<IPAddress, bool> _isJellyfinLan;
    private readonly Func<IReadOnlyCollection<IPNetwork>> _detected;
    private readonly ILogger<CoverAddressGuard> _logger;
    private readonly ConcurrentDictionary<string, byte> _warned = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="CoverAddressGuard"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="networkManager">Jellyfin's network manager. Required: without it the cover client cannot be built,
    /// so no cover is fetched, rather than the LAN check turning off unseen.</param>
    public CoverAddressGuard(ILogger<CoverAddressGuard> logger, INetworkManager networkManager)
        : this(
            () => Plugin.Instance?.Configuration,
            (networkManager ?? throw new ArgumentNullException(nameof(networkManager))).IsInLocalNetwork,
            DetectedNetworks,
            logger)
    {
    }

    internal CoverAddressGuard(
        Func<PluginConfiguration?> configuration,
        Func<IPAddress, bool> isJellyfinLan,
        Func<IReadOnlyCollection<IPNetwork>> detected,
        ILogger<CoverAddressGuard> logger)
    {
        _configuration = configuration;
        _isJellyfinLan = isJellyfinLan;
        _detected = detected;
        _logger = logger;
    }

    /// <summary>
    /// The networks the server is on: its interfaces (<see cref="PublicAddresses.LocalNetworks"/>) and, where the files
    /// exist (Linux), its on-link routes (<see cref="PublicAddresses.OnLinkRoutes"/>).
    /// </summary>
    /// <returns>The networks.</returns>
    /// <exception cref="HttpRequestException">The interfaces could not be read.</exception>
    public static IReadOnlyCollection<IPNetwork> DetectedNetworks()
        => PublicAddresses.LocalNetworks()
            .Concat(PublicAddresses.OnLinkRoutes(ReadRoutes(Ipv4RoutesFile), ReadRoutes(Ipv6RoutesFile)))
            .ToList();

    /// <summary>The connect callback: the guard as it stands at this connect.</summary>
    /// <param name="context">The connection context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The connected stream.</returns>
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        => await PublicAddresses.ConnectAsync(context, Networks(), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The networks as they stand now. A list line that is not a network, or an allow line shorter than
    /// <see cref="PublicAddresses.MinAllowedPrefix"/>, is skipped with one warning (the configuration page refuses both).
    /// </summary>
    /// <returns>The networks.</returns>
    public CoverNetworks Networks()
    {
        var config = _configuration();
        return new CoverNetworks(
            _detected(),
            _isJellyfinLan,
            Read(config?.CoverBlockedNetworks, 0, "block"),
            Read(config?.CoverAllowedNetworks, PublicAddresses.MinAllowedPrefix, "allow"));
    }

    private static string? ReadRoutes(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private List<IPNetwork> Read(IEnumerable<string>? lines, int minPrefix, string list)
    {
        var networks = new List<IPNetwork>();
        foreach (var line in lines ?? Enumerable.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (PublicAddresses.TryParseNetwork(line, out var network) && network.PrefixLength >= minPrefix)
            {
                networks.Add(network);
            }
            else if (_warned.TryAdd(list + "\n" + line, 0))
            {
                _logger.LogWarning("A cover {List} network line is not used (not a network, or an allow line shorter than /{Min}): {Line}", list, PublicAddresses.MinAllowedPrefix, line);
            }
        }

        return networks;
    }
}
