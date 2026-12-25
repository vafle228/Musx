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
        var publication = selected.Track.Sources[0];
        var source = track.Sources[0];
        // У аудиопотока есть фактическая длительность, но нет описания клипа и его вступления.
        track = track with
        {
            Kind = selected.Track.Kind == TrackKinds.Uncertain ? track.Kind : selected.Track.Kind,
            CoverUrl = track.CoverUrl ?? selected.Track.CoverUrl,
            Details = selected.Track.Details,
            Sources = [source with
            {
                Kind = publication.Kind,
                IntroMs = publication.IntroMs,
                Official = publication.Official,
                Channel = source.Channel ?? publication.Channel
            }]
        };

        var expiresAt = download ? ticket.State.ExpiresAt : ticket.State.MediaExpiresAt;
        var media = new Media(ticket.Url, expiresAt, ticket.Prepared.SizeBytes, audio.ContentType);
        var preparation = new Preparation(ticket.Id, track, selected.SourceId, selected.SelectionMode,
            ticket.State.ExpiresAt, media);

        return new Reservation(ticket, preparation);
    }
}
