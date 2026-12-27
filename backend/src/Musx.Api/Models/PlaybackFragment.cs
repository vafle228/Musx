namespace Musx.Api.Models;

internal sealed record PlaybackFragment(
    string TrackId, DateTimeOffset ObservedAt, long Size, string Format, long Offset, byte[] Bytes, DateTimeOffset Created);
