namespace Musx.Api.Models;

internal sealed record AudioPrefix(Task<bool> Activation, DateTimeOffset ExpiresAt)
{
    public TaskCompletionSource<byte[]?> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
