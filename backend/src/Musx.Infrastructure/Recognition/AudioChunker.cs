using Musx.Core.Recognition;

namespace Musx.Infrastructure.Recognition;

public sealed class AudioChunker
{
    public const int MaxBufferedBytes = 5 * 1024 * 1024;
    internal const int TargetMs = 25_000;
    internal const int MinimumMs = AudioFingerprint.MinimumSeconds * 1000;
    private readonly long sizeBytes;
    private readonly bool mp4;
    private readonly Mp3Frames? mp3;
    private Mp4Segments? segments;
    private byte[] buffer = [];
    private long position;
    private int count;
    private bool stopped;

    public AudioChunker(string format, long sizeBytes)
    {
        this.sizeBytes = sizeBytes;
        mp4 = format is "audio/mp4" or "mp4";
        if (format is "audio/mpeg" or "mp3")
            mp3 = new Mp3Frames();
    }

    public int BufferedBytes => count + (segments?.Init.Length ?? 0);

    public IReadOnlyList<AudioChunk> Append(long offset, ReadOnlySpan<byte> bytes)
    {
        if (offset < 0 || offset >= sizeBytes || bytes.IsEmpty || !mp4 && mp3 is null)
            return [];

        bytes = bytes[..(int)Math.Min(sizeBytes - offset, bytes.Length)];
        var chunks = new List<AudioChunk>();
        if (offset == 0 && (position > 0 || stopped))
        {
            position = 0;
            buffer.AsSpan(0, count).Clear();
            count = 0;
            stopped = false;
            segments = null;
            mp3?.Reset();
        }

        if (offset > position + count || offset < position)
        {
            // Произвольное смещение VBR MP3 не задаёт положение во времени. Для MP4 его даёт sidx.
            if (segments is null)
                return chunks;

            Drain(chunks, true);
            position = offset;
            buffer.AsSpan(0, count).Clear();
            count = 0;
            stopped = false;
        }

        var duplicate = position + count - offset;
        if (duplicate >= bytes.Length)
            return chunks;

        bytes = bytes[(int)duplicate..];
        while (!bytes.IsEmpty && !stopped)
        {
            var take = Math.Min(bytes.Length, MaxBufferedBytes - BufferedBytes);
            if (take <= 0)
            {
                Stop();
                break;
            }

            if (buffer.Length < count + take)
                Array.Resize(ref buffer, Math.Min(MaxBufferedBytes, Math.Max(count + take, buffer.Length * 2)));

            bytes[..take].CopyTo(buffer.AsSpan(count));
            count += take;
            bytes = bytes[take..];
            Drain(chunks, position + count == sizeBytes);
        }

        return chunks;
    }

    public IReadOnlyList<AudioChunk> Flush()
    {
        var chunks = new List<AudioChunk>();
        Drain(chunks, true);
        return chunks;
    }

    private void Drain(List<AudioChunk> chunks, bool flush)
    {
        while (count > 0)
        {
            var data = buffer.AsSpan(0, count);
            if (mp4 && segments is null)
            {
                segments = Mp4Segments.ReadIndex(data, sizeBytes);
                if (segments is null)
                {
                    if (count == sizeBytes && Mp4Segments.HasAudio(data))
                    {
                        chunks.Add(new AudioChunk(data.ToArray(), 0));
                        Consume(count);
                    }
                    return;
                }

                Consume(segments.FirstOffset);
                continue;
            }

            var consumed = mp3 is not null
                ? mp3.Extract(data, flush, chunks)
                : segments!.Extract(data, position, flush, chunks);
            if (consumed < 0)
            {
                Stop();
                return;
            }

            if (consumed == 0)
                return;

            Consume(consumed);
        }
    }

    private void Consume(int length)
    {
        position += length;
        count -= length;
        buffer.AsSpan(length, count).CopyTo(buffer);
        buffer.AsSpan(count, length).Clear();
    }

    private void Stop()
    {
        stopped = true;
        count = 0;
        buffer = [];
    }
}
