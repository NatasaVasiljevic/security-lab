using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class SmtpPasswordResetMailTransportTests
{
    private const string ValidHost = "smtp.example.test";
    private const int ValidPort = 587;
    private const string ValidUsername = "smtp-test-user";
    private const string ValidPassword = "smtp-test-password";

    [TestCase("")]
    [TestCase("   ")]
    [TestCase(" smtp.example.test")]
    [TestCase("smtp.example.test ")]
    [TestCase("https://smtp.example.test")]
    [TestCase("smtp.example.test/path")]
    [TestCase("smtp.example.test:587")]
    public async Task SendAsync_InvalidHost_ShouldReturnInvalidConfiguration(
        string host)
    {
        // Arrange
        using MailMessage message = CreateMessage();
        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                host,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidConfiguration));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_OversizedHost_ShouldReturnInvalidConfiguration()
    {
        // Arrange
        using MailMessage message = CreateMessage();
        SmtpPasswordResetMailTransport transport = CreateTransport();
        string host = new('a', 254);

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                host,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidConfiguration));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(65536)]
    [TestCase(int.MaxValue)]
    public async Task SendAsync_InvalidPort_ShouldReturnInvalidConfiguration(
        int port)
    {
        // Arrange
        using MailMessage message = CreateMessage();
        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                port,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidConfiguration));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [TestCase("", ValidPassword)]
    [TestCase("   ", ValidPassword)]
    [TestCase(ValidUsername, "")]
    [TestCase(ValidUsername, "   ")]
    [TestCase("", "")]
    public async Task SendAsync_InvalidCredentials_ShouldReturnInvalidConfiguration(
        string username,
        string password)
    {
        // Arrange
        using MailMessage message = CreateMessage();
        SmtpPasswordResetMailTransport transport = CreateTransport();

        NetworkCredential credentials =
            new(username, password);

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                credentials);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidConfiguration));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_MissingSender_ShouldReturnInvalidMessage()
    {
        // Arrange
        using MailMessage message = new()
        {
            Subject = "Password reset",
            Body = "Password reset test message"
        };

        message.To.Add("recipient@example.test");

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_MissingRecipient_ShouldReturnInvalidMessage()
    {
        // Arrange
        using MailMessage message = CreateMessage();
        message.To.Clear();

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_MultipleRecipients_ShouldReturnInvalidMessage()
    {
        // Arrange
        using MailMessage message = CreateMessage();
        message.To.Add("another@example.test");

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_CarbonCopyRecipient_ShouldReturnInvalidMessage()
    {
        // Arrange
        using MailMessage message = CreateMessage();
        message.CC.Add("copy@example.test");

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_BlindCarbonCopyRecipient_ShouldReturnInvalidMessage()
    {
        // Arrange
        using MailMessage message = CreateMessage();
        message.Bcc.Add("hidden@example.test");

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_HtmlMessage_ShouldReturnInvalidMessage()
    {
        // Arrange
        using MailMessage message = CreateMessage();
        message.IsBodyHtml = true;

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_MessageWithAttachment_ShouldReturnInvalidMessage()
    {
        // Arrange
        using MailMessage message = CreateMessage();

        message.Attachments.Add(
            Attachment.CreateAttachmentFromString(
                "Test attachment",
                "test.txt"));

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_MessageWithAlternateView_ShouldReturnInvalidMessage()
    {
        // Arrange
        using MailMessage message = CreateMessage();

        message.AlternateViews.Add(
            AlternateView.CreateAlternateViewFromString(
                "Alternate test content"));

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [TestCase("")]
    [TestCase("   ")]
    public async Task SendAsync_EmptySubject_ShouldReturnInvalidMessage(
        string subject)
    {
        // Arrange
        using MailMessage message = CreateMessage();
        message.Subject = subject;

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [TestCase("")]
    [TestCase("   ")]
    public async Task SendAsync_EmptyBody_ShouldReturnInvalidMessage(
        string body)
    {
        // Arrange
        using MailMessage message = CreateMessage();
        message.Body = body;

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                ValidHost,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidMessage));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_InvalidConfigurationAndMessage_ShouldReturnInvalidConfiguration()
    {
        // Arrange
        using MailMessage message = CreateMessage();
        message.To.Clear();

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                string.Empty,
                ValidPort,
                CreateCredentials());

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.InvalidConfiguration));

        Assert.That(result.IsSuccessful, Is.False);
    }

    [Test]
    public async Task SendAsync_PreCancelledOperation_ShouldPropagateCancellation()
    {
        // Arrange
        using MailMessage message = CreateMessage();
        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await transport.SendAsync(
                    message,
                    ValidHost,
                    ValidPort,
                    CreateCredentials(),
                    cancellation.Token);
            });
    }

    [Test]
    public async Task SendAsync_PreCancelledInvalidConfiguration_ShouldPropagateCancellation()
    {
        // Arrange
        using MailMessage message = CreateMessage();
        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        SmtpPasswordResetMailTransport transport = CreateTransport();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await transport.SendAsync(
                    message,
                    string.Empty,
                    0,
                    CreateCredentials(),
                    cancellation.Token);
            });
    }

    private static SmtpPasswordResetMailTransport CreateTransport() =>
        new(
            NullLogger<SmtpPasswordResetMailTransport>.Instance);

    private static MailMessage CreateMessage() =>
        new(
            "no-reply@example.test",
            "recipient@example.test")
        {
            Subject = "Password reset",
            Body = "Password reset test message",
            IsBodyHtml = false
        };

    private static NetworkCredential CreateCredentials() =>
        new(ValidUsername, ValidPassword);
}
