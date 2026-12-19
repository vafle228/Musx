using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;

namespace Musx.Api.Services;

public sealed class TastePreviewService
{
    private readonly TasteService taste;
    private readonly PreparationService preparations;

    public TastePreviewService(TasteService taste, PreparationService preparations)
    {
        this.taste = taste;
        this.preparations = preparations;
    }

    public async Task<TastePreview> PreviewAsync(
        Guid userId, string baseUrl, string trackId, CancellationToken cancellationToken)
    {
        if (!TrackFactory.IsValidId(trackId))
            throw new ApiException(ApiErrors.InvalidTrack);

        var track = await taste.GetTrackAsync(userId, trackId, cancellationToken);
        var owner = new PlaybackOwner(userId);
        var ticket = await preparations.PreparePreviewAsync(owner, baseUrl, track.TrackId, cancellationToken);
        var window = PreviewWindow.ForTrack(ticket.Prepared.Audio.Duration);

        return new TastePreview(ticket.Url, window.StartSeconds, window.DurationSeconds);
    }
}
