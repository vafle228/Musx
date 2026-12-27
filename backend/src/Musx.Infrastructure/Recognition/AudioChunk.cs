namespace Musx.Infrastructure.Recognition;

public sealed record AudioChunk(byte[] Audio, int StartMs, DateTimeOffset Received = default);
