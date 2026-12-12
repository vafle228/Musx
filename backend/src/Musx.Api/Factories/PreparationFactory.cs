using System.Security.Cryptography;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.Models;

namespace Musx.Api.Factories;

internal static class PreparationFactory
{
    public static Reservation Create(
        PlaybackOwner owner,
        string baseUrl,
        Entry selected,
        PreparedAudio prepared,
        DateTimeOffset now)
    {
        var id = Guid.NewGuid().ToString("N");
        var ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

        var audio = prepared.Audio;
        var state = new PreparationState(now, audio.ExpiresAt);
        var track = TrackFactory.Create(selected.Track.TrackId, audio);
        if (selected.Track.Kind != TrackKinds.Uncertain)
            track = track with { Kind = selected.Track.Kind };

        var media = new Media($"{baseUrl}/media/{id}?ticket={ticket}", state.MediaExpiresAt, prepared.SizeBytes, audio.ContentType);
        var preparation = new Preparation(id, track, selected.SourceId, selected.SelectionMode, state.ExpiresAt, media);

        return new Reservation(owner, ticket, preparation, state, prepared);
    }
}
