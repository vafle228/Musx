using System.Threading.Channels;
using Musx.Infrastructure.Mail.Interfaces;

namespace Musx.Api.IntegrationTests.Fakes;

public sealed class FakePasswordResetSender : IPasswordResetSender
{
    private readonly Channel<(string Recipient, Uri Link)> letters = Channel.CreateUnbounded<(string, Uri)>();

    public Task NextDelivery { get; set; } = Task.CompletedTask;

    public async Task SendAsync(string recipient, Uri link, CancellationToken cancellationToken)
    {
        var delivery = NextDelivery;
        NextDelivery = Task.CompletedTask;
        await letters.Writer.WriteAsync((recipient, link), cancellationToken);
        await delivery.WaitAsync(cancellationToken);
    }

    public async Task<(string Recipient, Uri Link)> ReceiveAsync() =>
        await letters.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
}
