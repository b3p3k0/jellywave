using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>Subset of <c>GET /api/themes</c>: every theme the station knows (built-ins and the operator's own).</summary>
public sealed class ThemeList
{
    /// <summary>
    /// Gets or sets the station's own default theme, which SUB/WAVE's player paints when a show's pin names a theme the
    /// station no longer lists (<c>util/theme-provenance.ts</c>); <c>/api/state</c> still names the stale pin.
    /// </summary>
    [JsonPropertyName("stationDefault")]
    public string? StationDefault { get; set; }

    /// <summary>Gets or sets the themes.</summary>
    [JsonPropertyName("themes")]
    public IReadOnlyList<ThemeEntry?>? Themes { get; set; }
}
