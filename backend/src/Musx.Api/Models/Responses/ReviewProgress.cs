namespace Musx.Api.Models.Responses;

public sealed record ReviewProgress(int Total, int Completed, int Skipped, ReviewPair? Pair);
