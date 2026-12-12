using Microsoft.AspNetCore.Mvc;

namespace Musx.Api.Models.Responses;

internal sealed record ApiError(int Status, string Code, string Title, int? RetryAfterSeconds = null)
{
    public ProblemDetails ToProblemDetails() => new()
    {
        Status = Status,
        Title = Title,
        Extensions = { ["code"] = Code }
    };
}
