using System.Security.Cryptography;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Api.Factories;

internal static class PreparationFactory
{
    public static Reservation Create(
        PlaybackOwner owner,
        string baseUrl,
        string videoId,
        bool manual,
        PreparedAudio prepared,
        DateTimeOffset now)
    {
        var id = Guid.NewGuid().ToString("N");
        var ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

        var audio = prepared.Audio;
        var state = new PreparationState(now, audio.ExpiresAt);
        var track = TrackFactory.Create(videoId, audio);

        var media = new Media($"{baseUrl}/media/{id}?ticket={ticket}", state.MediaExpiresAt, prepared.SizeBytes);
        var preparation = new Preparation(id, track, track.DefaultSourceId, manual ? "manual" : "auto", state.ExpiresAt, media);

        return new Reservation(owner, ticket, preparation, state, prepared);
    }
}
