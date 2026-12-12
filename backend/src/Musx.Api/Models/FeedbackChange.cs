using Musx.Api.Models.Responses;

namespace Musx.Api.Models;

internal sealed record FeedbackChange(string CurrentId, int Index, Replacement Replacement);
