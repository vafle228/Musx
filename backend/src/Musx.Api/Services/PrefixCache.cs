using Musx.Api.Exceptions;
using Musx.Api.Models;
using Musx.Infrastructure.Providers;

namespace Musx.Api.Services;

public sealed class PrefixCache
{
    private const int PrefixBytes = 256 * 1024;
    private const int Capacity = 64;
    private const int ConcurrentReads = 2;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(15);

    private readonly PlaybackTickets tickets;
    private readonly TimeProvider clock;
    private readonly CancellationToken stopping;
    private readonly Lock gate = new();
    private readonly Dictionary<string, AudioPrefix> entries = [];
    private int loading;

    public PrefixCache(PlaybackTickets tickets, TimeProvider clock, IHostApplicationLifetime lifetime)
    {
        this.tickets = tickets;
        this.clock = clock;
        stopping = lifetime.ApplicationStopping;
    }

    // Основной поток уже проверил билет в PlaybackTickets.Open и не ждёт фонового чтения.
    public ReadOnlyMemory<byte> Get(string preparationId, long start, long end)
    {
        if (start < 0 || start >= PrefixBytes || end < start)
            return default;

        AudioPrefix? prefix;
        lock (gate)
            prefix = entries.GetValueOrDefault(preparationId);

        if (prefix is null || prefix.Activation.IsCompleted || prefix.ExpiresAt <= clock.GetUtcNow())
            return default;

        var ready = prefix.Ready.Task;
        if (!ready.IsCompletedSuccessfully || ready.Result is not { } bytes || start >= bytes.Length)
            return default;

        var last = Math.Min(end, bytes.Length - 1);
        return bytes.AsMemory((int)start, (int)(last - start + 1));
    }

    public async Task WarmAsync(
        PlaybackOwner owner, string id, AudioStreamClient client, CancellationToken cancellationToken)
    {
        var reservation = tickets.GetPendingPreload(owner, id);
        cancellationToken.ThrowIfCancellationRequested();

        var (prefix, existing) = Reserve(id, reservation);
        if (existing)
        {
            var bytes = await prefix.Ready.Task.WaitAsync(cancellationToken);
            tickets.GetPendingPreload(owner, id);
            if (bytes is null)
                throw new ApiException(ApiErrors.Busy);

            return;
        }

        try
        {
            var bytes = await ReadAsync(client, reservation, cancellationToken);
            tickets.GetPendingPreload(owner, id);
            prefix.Ready.SetResult(bytes);
            _ = EvictAsync(id, prefix);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            tickets.GetPendingPreload(owner, id);
            throw new ApiException(ApiErrors.Timeout, exception);
        }
        finally
        {
            lock (gate)
            {
                loading--;
                if (prefix.Ready.TrySetResult(null))
                    entries.Remove(id);
            }
        }
    }

    private (AudioPrefix Prefix, bool Existing) Reserve(string id, Reservation reservation)
    {
        // Резервируем место и одно чтение вместе. Повторный запрос разделяет уже начатую загрузку.
        lock (gate)
        {
            if (entries.TryGetValue(id, out var prefix))
                return (prefix, true);

            if (entries.Count >= Capacity || loading >= ConcurrentReads)
                throw new ApiException(ApiErrors.Busy);

            prefix = new AudioPrefix(reservation.Activation.Task, reservation.State.ExpiresAt);
            entries.Add(id, prefix);
            loading++;
            return (prefix, false);
        }
    }

    private async Task<byte[]> ReadAsync(
        AudioStreamClient client, Reservation reservation, CancellationToken cancellationToken)
    {
        var remaining = reservation.State.ExpiresAt - clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero || reservation.Activation.Task.IsCompleted)
            throw new OperationCanceledException();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(remaining < ReadTimeout ? remaining : ReadTimeout);

        var bytes = new byte[Math.Min(PrefixBytes, reservation.Prepared.SizeBytes)];
        using var destination = new MemoryStream(bytes);
        var read = client.CopyToAsync(reservation.Prepared, 0, bytes.Length - 1, destination, timeout.Token);
        if (await Task.WhenAny(read, reservation.Activation.Task) != read)
            await timeout.CancelAsync();

        await read;
        timeout.Token.ThrowIfCancellationRequested();
        return bytes;
    }

    private async Task EvictAsync(string id, AudioPrefix prefix)
    {
        var remaining = prefix.ExpiresAt - clock.GetUtcNow();
        if (remaining > TimeSpan.Zero)
        {
            try
            {
                await prefix.Activation.WaitAsync(remaining, clock, stopping);
            }
            catch (TimeoutException)
            {
                // У неподтверждённого билета истёк срок.
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                // Не удерживаем массив до истечения билета после остановки сервиса.
            }
        }

        lock (gate)
            entries.Remove(id);
    }
}
