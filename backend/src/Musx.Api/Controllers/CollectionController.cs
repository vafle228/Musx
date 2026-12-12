using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Musx.Api.Filters;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("collection")]
[Tags("Library")]
[ServiceFilter<AccountSession>]
[ProducesResponseType<CollectionSnapshot>(Status200OK, MediaTypeNames.Application.Json)]
[ProducesProblem(Status400BadRequest)]
[ProducesProblem(Status401Unauthorized)]
public sealed class CollectionController : ControllerBase
{
    private readonly AccountSession session;
    private readonly CollectionService collection;

    public CollectionController(AccountSession session, CollectionService collection)
    {
        this.session = session;
        this.collection = collection;
    }

    [HttpGet(Name = "GetCollection")]
    [EndpointSummary("Получить лайки, плейлисты и любимые альбомы слушателя")]
    public Task<CollectionSnapshot> GetCollectionAsync(CancellationToken cancellationToken) =>
        collection.GetAsync(session.Id, cancellationToken);

    [HttpPut("likes/{trackId}", Name = "LikeTrack")]
    [EndpointSummary("Добавить запись YouTube в «Мне нравится»")]
    [ProducesProblem(Status422UnprocessableEntity)]
    [ProducesProblem(Status429TooManyRequests)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public Task<CollectionSnapshot> LikeTrackAsync(string trackId, CancellationToken cancellationToken) =>
        collection.AddTrackAsync(session.Id, null, trackId, cancellationToken);

    [HttpDelete("likes/{trackId}", Name = "UnlikeTrack")]
    [EndpointSummary("Убрать запись из «Мне нравится»")]
    public Task<CollectionSnapshot> UnlikeTrackAsync(string trackId, CancellationToken cancellationToken) =>
        collection.RemoveTrackAsync(session.Id, null, trackId, cancellationToken);

    [HttpPost("playlists", Name = "CreatePlaylist")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Создать личный плейлист")]
    public Task<CollectionSnapshot> CreatePlaylistAsync([FromBody] PlaylistName request, CancellationToken cancellationToken) =>
        collection.CreatePlaylistAsync(session.Id, request, cancellationToken);

    [HttpPatch("playlists/{id}", Name = "RenamePlaylist")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Переименовать плейлист")]
    [ProducesProblem(Status404NotFound)]
    public Task<CollectionSnapshot> RenamePlaylistAsync(
        Guid id, [FromBody] PlaylistName request, CancellationToken cancellationToken) =>
        collection.RenamePlaylistAsync(session.Id, id, request, cancellationToken);

    [HttpDelete("playlists/{id}", Name = "DeletePlaylist")]
    [EndpointSummary("Удалить плейлист вместе с его записями")]
    [ProducesProblem(Status404NotFound)]
    public Task<CollectionSnapshot> DeletePlaylistAsync(Guid id, CancellationToken cancellationToken) =>
        collection.DeletePlaylistAsync(session.Id, id, cancellationToken);

    [HttpPut("playlists/{id}/tracks/{trackId}", Name = "AddPlaylistTrack")]
    [EndpointSummary("Добавить запись YouTube в конец плейлиста")]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status422UnprocessableEntity)]
    [ProducesProblem(Status429TooManyRequests)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public Task<CollectionSnapshot> AddPlaylistTrackAsync(Guid id, string trackId, CancellationToken cancellationToken) =>
        collection.AddTrackAsync(session.Id, id, trackId, cancellationToken);

    [HttpDelete("playlists/{id}/tracks/{trackId}", Name = "RemovePlaylistTrack")]
    [EndpointSummary("Убрать запись из плейлиста")]
    [ProducesProblem(Status404NotFound)]
    public Task<CollectionSnapshot> RemovePlaylistTrackAsync(Guid id, string trackId, CancellationToken cancellationToken) =>
        collection.RemoveTrackAsync(session.Id, id, trackId, cancellationToken);

    [HttpPut("albums/{album}", Name = "SaveAlbum")]
    [EndpointSummary("Добавить альбом в избранное")]
    [EndpointDescription("Укажите ключ yt_ с ID публичного плейлиста YouTube до 100 записей или название демоальбома.")]
    [ProducesProblem(Status422UnprocessableEntity)]
    [ProducesProblem(Status429TooManyRequests)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public Task<CollectionSnapshot> SaveAlbumAsync(string album, CancellationToken cancellationToken) =>
        collection.SaveAlbumAsync(session.Id, album, cancellationToken);

    [HttpDelete("albums/{album}", Name = "RemoveSavedAlbum")]
    [EndpointSummary("Убрать альбом из избранного")]
    public Task<CollectionSnapshot> RemoveSavedAlbumAsync(string album, CancellationToken cancellationToken) =>
        collection.RemoveAlbumAsync(session.Id, album, cancellationToken);
}
