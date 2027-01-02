using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.Jellywave.Configuration;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// The Finn scenes (branding piece 2, card P2a): nine square pictures embedded in the plugin, one per station, shown when
/// the station has no picture of its own (a plain stream without a logo, a SUB/WAVE station that is idle or plays a track
/// without art). A station keeps its scene in <see cref="StationDefinition.LogoScene"/>; the configuration page picks a
/// random one no other station holds, and <see cref="AssignMissing"/> gives one to a station saved without it.
/// </summary>
public static class StationScenes
{
    /// <summary>The media type of every scene.</summary>
    public const string MimeType = "image/jpeg";

    private const string ResourcePrefix = "Jellyfin.Plugin.Jellywave.Assets.scenes.finn-";

    /// <summary>
    /// Gets the scene names, in the brand sheet's order. The configuration page holds the same list.
    /// </summary>
    public static IReadOnlyList<string> Names { get; } = ["dj", "drums", "synth", "openmic", "lounge", "crates", "campfire", "transistor", "underwater"];

    /// <summary>
    /// Whether a name is one of the scenes (exact, lower case).
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>True for a scene name.</returns>
    public static bool IsKnown(string? name) => name is not null && Names.Contains(name, StringComparer.Ordinal);

    /// <summary>
    /// Opens a scene's embedded JPEG.
    /// </summary>
    /// <param name="name">A scene name.</param>
    /// <returns>The stream, or null for an unknown name or a missing resource.</returns>
    public static Stream? Open(string? name)
        => IsKnown(name) ? typeof(StationScenes).Assembly.GetManifestResourceStream(ResourcePrefix + name + ".jpg") : null;

    /// <summary>
    /// Gets the scene a station shows: its own when it is a known name, otherwise the one its id points at (the same
    /// starting point <see cref="AssignMissing"/> uses), so a station is never without one.
    /// </summary>
    /// <param name="station">The station.</param>
    /// <returns>A scene name.</returns>
    public static string For(StationDefinition station)
    {
        ArgumentNullException.ThrowIfNull(station);
        return IsKnown(station.LogoScene) ? station.LogoScene : Names[StartIndex(station.Id)];
    }

    /// <summary>
    /// Gives every station without a known scene one that no other station holds yet, in list order, starting from the
    /// scene its id points at; when all nine are taken, the one its id points at. Stations that have a scene keep it.
    /// </summary>
    /// <param name="config">The configuration, changed in place.</param>
    /// <returns>True when a station got a scene (the configuration should be saved).</returns>
    public static bool AssignMissing(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Stations is null)
        {
            return false;
        }

        var stations = config.Stations.Where(s => s is not null).ToList();
        var used = stations.Where(s => IsKnown(s.LogoScene)).Select(s => s.LogoScene).ToHashSet(StringComparer.Ordinal);
        var changed = false;
        foreach (var station in stations.Where(s => !IsKnown(s.LogoScene)))
        {
            var start = StartIndex(station.Id);
            var pick = Enumerable.Range(0, Names.Count).Select(i => Names[(start + i) % Names.Count]).FirstOrDefault(n => !used.Contains(n)) ?? Names[start];
            station.LogoScene = pick;
            used.Add(pick);
            changed = true;
        }

        return changed;
    }

    // A stable index from the id (not string.GetHashCode, which changes per process).
    private static int StartIndex(string? id)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(id ?? string.Empty));
        return (int)(BitConverter.ToUInt32(hash, 0) % (uint)Names.Count);
    }
}
