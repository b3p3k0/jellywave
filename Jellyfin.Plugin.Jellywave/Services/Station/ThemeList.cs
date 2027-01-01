using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>Subset of <c>GET /api/themes</c>: every theme the station knows (built-ins and the operator's own).</summary>
public sealed class ThemeList
{
    /// <summary>Gets or sets the themes.</summary>
    [JsonPropertyName("themes")]
    public IReadOnlyList<ThemeEntry?>? Themes { get; set; }
}
