using System;
using System.Net;
using System.Reflection;
using MediaBrowser.Common.Net;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>Jellyfin's network manager for tests, answering only the LAN check (card B1).</summary>
public class NetworkManagerStub : DispatchProxy
{
    public Func<IPAddress, bool> Lan { get; set; } = _ => false;

    public static INetworkManager Create(Func<IPAddress, bool> lan)
    {
        var manager = Create<INetworkManager, NetworkManagerStub>();
        ((NetworkManagerStub)(object)manager).Lan = lan;
        return manager;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        => targetMethod?.Name == nameof(INetworkManager.IsInLocalNetwork) && args?[0] is IPAddress address
            ? Lan(address)
            : throw new NotSupportedException(targetMethod?.Name);
}
