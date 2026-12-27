namespace Musx.Api.Models.Responses;

public sealed record ReviewPair(Guid Id, ReviewCard A, ReviewCard B, ReviewPrediction? Prediction);
