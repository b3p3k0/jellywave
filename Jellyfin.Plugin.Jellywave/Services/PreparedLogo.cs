namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// The outcome of <see cref="StationLogos.PrepareAsync"/>: the image a station's item should get, already downloaded
/// when it is the station's own logo.
/// </summary>
public sealed class PreparedLogo
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PreparedLogo"/> class.
    /// </summary>
    /// <param name="stationId">The station id.</param>
    /// <param name="key">The logo key (<see cref="StationLogos.KeyOf"/>).</param>
    /// <param name="image">The downloaded logo, or null for the station's Finn scene.</param>
    /// <param name="scene">The station's Finn scene (<see cref="StationScenes.Names"/>), used when <paramref name="image"/> is null.</param>
    public PreparedLogo(string stationId, string key, StationImage? image, string? scene = null)
    {
        StationId = stationId;
        Key = key;
        Image = image;
        Scene = scene;
    }

    /// <summary>Gets the station id.</summary>
    public string StationId { get; }

    /// <summary>Gets the logo key: station id, kind, logo URL and Finn scene.</summary>
    public string Key { get; }

    /// <summary>Gets the downloaded logo, or null when the station's Finn scene stands in.</summary>
    public StationImage? Image { get; }

    /// <summary>Gets the station's Finn scene, saved when <see cref="Image"/> is null.</summary>
    public string? Scene { get; }
}
