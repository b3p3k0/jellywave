using System;
using System.Collections.Generic;
using System.Net;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// What the cover guard weighs besides the fixed ranges (card B1): the networks the server detects (its interfaces and,
/// on Linux, its on-link routes), Jellyfin's own "LAN networks" check, and the admin's block and allow lists.
/// </summary>
public sealed class CoverNetworks
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CoverNetworks"/> class.
    /// </summary>
    /// <param name="detected">The networks the server is on.</param>
    /// <param name="isJellyfinLan">Jellyfin's "LAN networks" check (<c>INetworkManager.IsInLocalNetwork</c>).</param>
    /// <param name="blocked">The admin's networks to block.</param>
    /// <param name="allowedNetworks">The admin's networks to allow anyway.</param>
    public CoverNetworks(
        IReadOnlyCollection<IPNetwork> detected,
        Func<IPAddress, bool> isJellyfinLan,
        IReadOnlyCollection<IPNetwork> blocked,
        IReadOnlyCollection<IPNetwork> allowedNetworks)
    {
        ArgumentNullException.ThrowIfNull(detected);
        ArgumentNullException.ThrowIfNull(isJellyfinLan);
        ArgumentNullException.ThrowIfNull(blocked);
        ArgumentNullException.ThrowIfNull(allowedNetworks);
        Detected = detected;
        IsJellyfinLan = isJellyfinLan;
        Blocked = blocked;
        AllowedNetworks = allowedNetworks;
    }

    /// <summary>Gets the networks the server is on.</summary>
    public IReadOnlyCollection<IPNetwork> Detected { get; }

    /// <summary>Gets Jellyfin's "LAN networks" check.</summary>
    public Func<IPAddress, bool> IsJellyfinLan { get; }

    /// <summary>Gets the admin's networks to block; block wins over everything.</summary>
    public IReadOnlyCollection<IPNetwork> Blocked { get; }

    /// <summary>Gets the admin's networks to allow anyway (detected networks and the private ranges only).</summary>
    public IReadOnlyCollection<IPNetwork> AllowedNetworks { get; }
}
