namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>A plain stream's track cover, ready to apply; <see cref="Image"/> is null when the item already shows it.</summary>
/// <param name="StationId">The station id.</param>
/// <param name="Url">The cover URL the stream named.</param>
/// <param name="Image">The downloaded image, or null.</param>
public sealed record PreparedCover(string StationId, string Url, StationImage? Image);
