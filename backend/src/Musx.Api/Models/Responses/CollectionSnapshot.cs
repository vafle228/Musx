using System.Text.Json.Serialization;

namespace Musx.Api.Models.Responses;

public sealed record CollectionSnapshot(
    Track[] Likes, PlaylistDetails[] Playlists, string[] Albums,
    [property: JsonPropertyName("youtubeAlbums")] AlbumDetails[] YouTubeAlbums,
    AlbumDetails[] YandexAlbums);
