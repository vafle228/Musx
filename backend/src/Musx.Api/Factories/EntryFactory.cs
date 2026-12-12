using Musx.Api.Exceptions;
using Musx.Api.Models.Responses;

namespace Musx.Api.Factories;

internal static class EntryFactory
{
    public static void ValidateTrack(string id, string? sourceId)
    {
        if (!TrackFactory.IsValidId(id))
            throw new ApiException(ApiErrors.InvalidTrack);

        if (sourceId is not null && sourceId != TrackFactory.SourceId(id))
            throw new ApiException(ApiErrors.InvalidSource);
    }

    public static Entry Create(Track track, string origin, string? sourceId = null) =>
        new(Guid.NewGuid().ToString("N"), track, sourceId ?? track.DefaultSourceId,
            sourceId is null ? "auto" : "manual", origin);
}
