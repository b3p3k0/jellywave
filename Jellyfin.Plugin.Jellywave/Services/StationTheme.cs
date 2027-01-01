using System.Collections.Generic;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// A station theme the station page may paint (station colours, card C1): its id, its mode and the colour tokens that
/// passed <see cref="StationColors"/>, under short names (<c>accent</c>, <c>bg</c>, <c>surface</c>, <c>ink</c>,
/// <c>muted</c>, <c>line</c>). Built only by <see cref="StationColors"/>; never changed after.
/// </summary>
public sealed class StationTheme
{
    /// <summary>
    /// Initializes a new instance of the <see cref="StationTheme"/> class.
    /// </summary>
    /// <param name="id">The theme id.</param>
    /// <param name="mode">The mode, <c>light</c>, <c>dark</c> or null.</param>
    /// <param name="tokens">The checked colour tokens by short name.</param>
    public StationTheme(string id, string? mode, IReadOnlyDictionary<string, string> tokens)
    {
        Id = id;
        Mode = mode;
        Tokens = tokens;
    }

    /// <summary>Gets the theme id.</summary>
    public string Id { get; }

    /// <summary>Gets the mode: <c>light</c>, <c>dark</c>, or null when the station sent neither.</summary>
    public string? Mode { get; }

    /// <summary>Gets the checked colour tokens by short name; <c>accent</c> is always present.</summary>
    public IReadOnlyDictionary<string, string> Tokens { get; }
}
