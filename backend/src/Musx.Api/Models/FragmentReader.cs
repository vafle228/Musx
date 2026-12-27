using Musx.Infrastructure.Recognition;

namespace Musx.Api.Models;

internal sealed record FragmentReader(
    AudioChunker Reader, Guid Revision, string Format, DateTimeOffset Created, DateTimeOffset LastWrite);
