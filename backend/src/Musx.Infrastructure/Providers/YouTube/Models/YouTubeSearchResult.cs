namespace Musx.Infrastructure.Providers.YouTube.Models;

public sealed record YouTubeSearchResult(
    string VideoId, string Title, string Artist, TimeSpan Duration, string Kind, bool Public = true);
