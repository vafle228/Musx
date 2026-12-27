namespace Musx.Api.Models.Responses;

public sealed record ReviewPrediction(string Outcome, double Confidence, string Reason);
