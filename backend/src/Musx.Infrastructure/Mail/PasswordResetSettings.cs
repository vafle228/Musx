using System.Net;
using System.Net.Mail;

namespace Musx.Infrastructure.Mail;

public sealed class PasswordResetSettings
{
    public const string SectionName = "PasswordReset";

    public string Host { get; init; } = "";
    public int Port { get; init; } = 587;
    public bool EnableSsl { get; init; } = true;
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public string From { get; init; } = "no-reply@musx.local";
    public string PublicUrl { get; init; } = "";
    public bool Enabled => !string.IsNullOrWhiteSpace(Host);

    public bool IsValid() =>
        !Enabled || Port is >= 1 and <= 65535
        && MailAddress.TryCreate(From, out _)
        && (EnableSsl || IsLocalMailbox())
        && (Username.Length == 0 && Password.Length == 0 || EnableSsl && Username.Length > 0 && Password.Length > 0)
        && Uri.TryCreate(PublicUrl, UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)
        && url.UserInfo.Length == 0 && url.Fragment.Length == 0 && url.Query.Length == 0;

    private bool IsLocalMailbox() =>
        Host.Equals("mailpit", StringComparison.OrdinalIgnoreCase)
        || Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || IPAddress.TryParse(Host, out var address) && IPAddress.IsLoopback(address);
}
