using System.Collections.Generic;

namespace Jellyfin.Plugin.Jellywave.Api;

/// <summary>
/// The station's theme as the Feed route hands it to the page (station colours, card C1): a copy of the poller's checked
/// theme, so the framework serializes only this route-owned type.
/// </summary>
public sealed class FeedTheme
{
    /// <summary>Gets or sets the theme id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the mode: <c>light</c>, <c>dark</c>, or null.</summary>
    public string? Mode { get; set; }

    /// <summary>Gets or sets the checked colour tokens by short name (<c>accent</c>, <c>bg</c>, <c>surface</c>, <c>ink</c>, <c>muted</c>, <c>line</c>).</summary>
    public IReadOnlyDictionary<string, string> Tokens { get; set; } = new Dictionary<string, string>();
}
