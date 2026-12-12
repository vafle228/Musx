namespace Musx.Infrastructure.Mail.Interfaces;

public interface IPasswordResetSender
{
    Task SendAsync(string recipient, Uri link, CancellationToken cancellationToken);
}
