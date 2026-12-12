using System.Net;
using System.Net.Mail;
using System.Text;
using Musx.Infrastructure.Mail.Interfaces;

namespace Musx.Infrastructure.Mail;

public sealed class SmtpPasswordResetSender : IPasswordResetSender
{
    private readonly PasswordResetSettings settings;

    public SmtpPasswordResetSender(PasswordResetSettings settings)
    {
        this.settings = settings;
    }

    public async Task SendAsync(string recipient, Uri link, CancellationToken cancellationToken)
    {
        using var client = new SmtpClient(settings.Host, settings.Port) { EnableSsl = settings.EnableSsl };
        if (settings.Username.Length > 0)
            client.Credentials = new NetworkCredential(settings.Username, settings.Password);

        using var message = new MailMessage(new MailAddress(settings.From), new MailAddress(recipient))
        {
            Subject = "Новый пароль для MusX",
            BodyEncoding = Encoding.UTF8,
            Body = $"""
                Чтобы задать новый пароль, перейди по ссылке в течение часа.

                {link.AbsoluteUri}

                Если ты не запрашивал смену пароля, просто проигнорируй это письмо.
                """
        };

        await client.SendMailAsync(message, cancellationToken);
    }
}
