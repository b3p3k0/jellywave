using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// One theme of <c>GET /api/themes</c>. Token values are read as JSON elements so that a value of another JSON type
/// drops that token (<see cref="StationColors"/>) rather than the whole list.
/// </summary>
public sealed class ThemeEntry
{
    /// <summary>Gets or sets the theme id.</summary>
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    /// <summary>Gets or sets the mode, <c>light</c> or <c>dark</c>.</summary>
    [JsonPropertyName("mode")]
    public string? Mode { get; set; }

    /// <summary>Gets or sets the CSS custom properties, keyed by property name (<c>--accent</c>).</summary>
    [JsonPropertyName("tokens")]
    public IReadOnlyDictionary<string, JsonElement>? Tokens { get; set; }
}
