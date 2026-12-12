using AwesomeAssertions;
using Musx.Infrastructure.Mail;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Mail;

[TestFixture]
public sealed class PasswordResetSettingsTests
{
    [Test]
    public void Validate_AllowsStartupWithoutPublicUrl_WhenMailIsDisabled()
    {
        var settings = new PasswordResetSettings();

        settings.IsValid().Should().BeTrue();
        settings.Enabled.Should().BeFalse();
    }

    [TestCase("http://localhost:8080/", true)]
    [TestCase("http://127.0.0.1:8080/", true)]
    [TestCase("https://musx.example/app/", true)]
    [TestCase("http://musx.example/", false)]
    [TestCase("https://musx.example/?param=value", false)]
    [TestCase("https://musx.example/#reset=other", false)]
    [TestCase("https://user:password@musx.example/", false)]
    [TestCase("file:///musx/", false)]
    [TestCase("", false)]
    public void Validate_ChecksOriginOfResetLink_WhenMailIsConfigured(string url, bool valid)
    {
        var settings = new PasswordResetSettings { Host = "mailpit", PublicUrl = url };

        settings.IsValid().Should().Be(valid);
    }

    [TestCase("mailpit", true)]
    [TestCase("localhost", true)]
    [TestCase("127.0.0.1", true)]
    [TestCase("::1", true)]
    [TestCase("mailpit.example", false)]
    [TestCase("localhost.example", false)]
    [TestCase("192.168.1.5", false)]
    [TestCase("smtp.example", false)]
    public void Validate_AllowsPlaintextOnlyForLocalMailbox_WhenRelayIsAnonymous(string host, bool valid)
    {
        var settings = new PasswordResetSettings { Host = host, PublicUrl = "https://musx.example/", EnableSsl = false };

        settings.IsValid().Should().Be(valid);
    }

    [Test]
    public void Validate_RejectsSmtpCredentials_WhenTlsIsDisabled()
    {
        var settings = new PasswordResetSettings
        {
            Host = "mailpit",
            PublicUrl = "https://musx.example/",
            Username = "user",
            Password = "password",
            EnableSsl = false
        };

        settings.IsValid().Should().BeFalse();
    }

    [Test]
    public void Validate_AllowsRemoteSmtp_WhenTlsIsEnabled()
    {
        var settings = new PasswordResetSettings { Host = "smtp.example", PublicUrl = "https://musx.example/" };

        settings.IsValid().Should().BeTrue();
    }
}
