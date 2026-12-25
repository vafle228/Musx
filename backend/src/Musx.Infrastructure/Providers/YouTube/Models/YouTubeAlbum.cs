namespace Musx.Infrastructure.Providers.YouTube.Models;

public sealed record YouTubeAlbum(string Name, YouTubeSearchResult[] Tracks, bool Public = false);
