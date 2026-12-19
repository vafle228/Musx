using Musx.Api.Models.Requests;

namespace Musx.Api.Models.Responses;

public sealed record WaveSettings(RecommendationSettings Recommendations, PlaybackQueue Queue);
