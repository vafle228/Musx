using System.ComponentModel.DataAnnotations;

namespace Musx.Api.Models.Requests;

public sealed record Activation(
    string PreparationId,
    string? SkippedEntryId = null,
    [Range(1, int.MaxValue)] int? AdvanceCount = null);
