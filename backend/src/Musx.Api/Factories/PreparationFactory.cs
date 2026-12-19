using System.Security.Cryptography;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.YouTube.Exceptions;

namespace Musx.Api.Factories;

internal static class PreparationFactory
{
    public static MediaTicket CreateTicket(
        PlaybackOwner owner,
        string baseUrl,
        YandexSession? connection,
        PreparedAudio prepared,
        DateTimeOffset now)
    {
        if (prepared.Audio.ExpiresAt <= now)
            throw new YouTubeException(YouTubeErrorCode.InvalidLink);

        var id = Guid.NewGuid().ToString("N");
        var ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var state = new PreparationState(now, prepared.Audio.ExpiresAt);
        var url = $"{baseUrl}/media/{id}?ticket={ticket}";

        return new MediaTicket(owner, id, ticket, url, state, prepared, connection?.Id, connection?.Disconnected ?? default);
    }

    public static Reservation Create(MediaTicket ticket, Entry selected, bool download = false)
    {
        var audio = ticket.Prepared.Audio;
        var track = TrackFactory.Create(selected.Track.TrackId, audio);
        if (selected.Track.Kind != TrackKinds.Uncertain)
            track = track with { Kind = selected.Track.Kind };

        var expiresAt = download ? ticket.State.ExpiresAt : ticket.State.MediaExpiresAt;
        var media = new Media(ticket.Url, expiresAt, ticket.Prepared.SizeBytes, audio.ContentType);
        var preparation = new Preparation(ticket.Id, track, selected.SourceId, selected.SelectionMode,
            ticket.State.ExpiresAt, media);

        return new Reservation(ticket, preparation);
    }
}
