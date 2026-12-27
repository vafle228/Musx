using Musx.Infrastructure.Persistence.Recognition;

namespace Musx.Worker;

public sealed class FragmentInbox
{
    private readonly Lock gate = new();
    private readonly List<IncomingAudio> pending = [];
    private readonly TimeProvider clock;
    private int bytes;
    private long lost;

    public FragmentInbox(TimeProvider clock)
    {
        this.clock = clock;
    }

    public long TakeLosses() => Interlocked.Exchange(ref lost, 0);

    public async Task<bool> AcceptAsync(Guid revision, string format, int startMs, int length, Stream source,
        DateTimeOffset expires, CancellationToken token)
    {
        // Время ожидания карточки и отправки в API входит в общий срок жизни фрагмента.
        var now = clock.GetUtcNow();
        if (expires <= now)
            return false;
        if (expires > now + RecognitionSettings.Lifetime)
            expires = now + RecognitionSettings.Lifetime;

        if (Interlocked.Add(ref bytes, length) > RecognitionSettings.BufferBytes)
        {
            Interlocked.Add(ref bytes, -length);
            Interlocked.Increment(ref lost);
            return false;
        }

        var accepted = false;
        try
        {
            var buffer = new byte[length];
            await source.ReadExactlyAsync(buffer, token);
            var fragment = new IncomingAudio(revision, startMs, format, buffer, expires);

            // Между проверкой повтора и добавлением Worker не должен успеть выбрать тот же участок дважды.
            lock (gate)
            {
                now = clock.GetUtcNow();
                if (expires <= now)
                    return false;

                if (pending.Any(p => p.Revision == revision && p.StartMs == startMs && p.ExpiresAt > now
                    && p.Data.Length == length
                    && p.Data.AsSpan().SequenceEqual(buffer)))
                    return true;

                pending.Add(fragment);
                accepted = true;
            }

            return true;
        }
        finally
        {
            if (!accepted)
                Interlocked.Add(ref bytes, -length);
        }
    }

    public IncomingAudio? Next(Guid revision)
    {
        // Выбранный фрагмент остаётся в очереди до успешной записи или окончательного отказа.
        lock (gate)
            return pending.FirstOrDefault(p => p.Revision == revision && p.ExpiresAt > clock.GetUtcNow());
    }

    public Guid[] Revisions()
    {
        // Снимок для проверки доступности, запрос в БД выполняется снаружи.
        lock (gate)
            return pending.Select(p => p.Revision).Distinct().ToArray();
    }

    public void Drop(IncomingAudio? item)
    {
        // Резерв памяти снимаем ровно один раз при одновременном отзыве доступа и завершении анализа.
        lock (gate)
        {
            if (item != null && pending.Remove(item))
                Interlocked.Add(ref bytes, -item.Data.Length);
        }
    }

    public void Purge(Guid[] closed)
    {
        var now = clock.GetUtcNow();
        // При очистке сохраняем поступившие после запроса участки других публикаций.
        lock (gate)
        {
            for (var i = pending.Count - 1; i >= 0; i--)
            {
                var item = pending[i];
                if (item.ExpiresAt > now && !closed.Contains(item.Revision))
                    continue;

                pending.RemoveAt(i);
                Interlocked.Add(ref bytes, -item.Data.Length);
                Interlocked.Increment(ref lost);
            }
        }
    }
}
