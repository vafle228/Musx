using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;

namespace Musx.Api.Services;

public sealed class WaveSettingsService
{
    private readonly PlaybackStore store;
    private readonly WaveService wave;
    private readonly PlaySignals signals;
    private readonly TimeProvider clock;

    public WaveSettingsService(PlaybackStore store, WaveService wave, PlaySignals signals, TimeProvider clock)
    {
        this.store = store;
        this.wave = wave;
        this.signals = signals;
        this.clock = clock;
    }

    public async Task<WaveSettings> UpdateAsync(
        PlaybackOwner owner, long revision, SettingsPatch request, CancellationToken cancellationToken)
    {
        var mode = request.Recommendations.Balance;
        if (!WaveModes.IsValid(mode))
            throw new ApiException(ApiErrors.InvalidRequest);

        var queue = await ApplyAsync(owner, revision, mode, request.LikedTrackIds, cancellationToken);
        return new WaveSettings(request.Recommendations, queue);
    }

    public Task<PlaybackQueue> RefreshAsync(
        PlaybackOwner owner, long revision, RefreshWave request, CancellationToken cancellationToken) =>
        ApplyAsync(owner, revision, null, request.LikedTrackIds, cancellationToken);

    private async Task<PlaybackQueue> ApplyAsync(
        PlaybackOwner owner, long revision, string? mode, string[]? likes, CancellationToken cancellationToken)
    {
        if (revision < 0 || likes?.Any(id => !TrackFactory.IsValidId(id)) == true)
            throw new ApiException(ApiErrors.InvalidRequest);

        var session = await store.GetSessionAsync(owner, cancellationToken, revision);
        var now = clock.GetUtcNow();
        var changed = mode is not null && mode != session.Queue.WaveMode;
        var expired = await signals.NeedsRefreshAsync(owner, session, now, cancellationToken);
        if (!changed && !expired)
            return session.Queue;

        if (expired)
            session = session with { MoodSince = now };

        if (changed)
            session = session with { Queue = session.Queue with { WaveMode = mode! }, ModeSince = now };

        // Радио может ждать ответа площадок. Под блокировкой повторно проверяем версию
        // и берём последнюю позицию, которую плеер обновляет без смены версии очереди.
        if (session.Queue.WaveActive && session.Queue.Current is not null)
            session = await wave.RefreshAsync(owner, session, likes, cancellationToken);

        return await store.UpdateAsync(owner, revision, current => Task.FromResult(session with
        {
            Queue = session.Queue with { PositionMs = current.Queue.PositionMs },
            RefreshedAt = now
        }), cancellationToken);
    }
}
