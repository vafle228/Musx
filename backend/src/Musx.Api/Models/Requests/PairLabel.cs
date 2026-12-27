namespace Musx.Api.Models.Requests;

public sealed record PairLabel(Guid Id, string Answer, string? Treatment = null, string? Comment = null,
    bool Manual = false);
