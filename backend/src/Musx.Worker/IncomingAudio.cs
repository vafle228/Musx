namespace Musx.Worker;

public sealed record IncomingAudio(Guid Revision, int StartMs, string Format, byte[] Data, DateTimeOffset ExpiresAt);
