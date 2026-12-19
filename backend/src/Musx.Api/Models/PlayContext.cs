using Musx.Api.Models.Responses;

namespace Musx.Api.Models;

internal sealed record PlayContext(Track Track, string EntryId, bool Explicit, string? Category);
