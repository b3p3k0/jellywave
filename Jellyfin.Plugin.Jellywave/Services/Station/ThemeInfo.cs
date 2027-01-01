using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>The effective theme (<c>state.theme</c>): the on-air show's theme, else the station's default.</summary>
public sealed class ThemeInfo
{
    /// <summary>Gets or sets the effective theme id.</summary>
    [JsonPropertyName("active")]
    public string? Active { get; set; }
}
