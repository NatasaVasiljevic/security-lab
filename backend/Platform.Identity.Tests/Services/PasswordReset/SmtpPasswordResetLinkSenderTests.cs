using System.Globalization;
using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Options.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[Category("IDN-04")]
public sealed class SmtpPasswordResetLinkSenderTests
{
    private const string ValidToken =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopA";

    private const string RecipientEmail =
        "recipient@example.test";

    private const string SenderEmail =
        "no-reply@example.test";

    private const string SmtpHost =
        "smtp.example.test";

    private const string SmtpUsername =
        "smtp-test-user";

    private const string SmtpPassword =
        "smtp-test-secret";

    private const string FrontendUrl =
        "https://scutum.example.test/reset-password";

    private const int SmtpPort = 587;

    private static readonly DateTimeOffset Now =
        new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid AccountId =
        Guid.Parse("11111111-1111-4111-8111-111111111111");

    [Test]
    public async Task SendAsync_EmptyAccountId_ShouldReturnInvalidRequest()
    {
        // Arrange
        TestContextData context = new();

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                Guid.Empty,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidRequest));

        context.TokenGenerator.VerifyNoOtherCalls();
        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("invalid-token")]
    [TestCase("token&redirect=https://unexpected.example.test")]
    [TestCase("token#fragment")]
    [TestCase("token\r\n")]
    public async Task SendAsync_InvalidToken_ShouldReturnInvalidRequest(
        string rawToken)
    {
        // Arrange
        TestContextData context = new();

        string hash = string.Empty;

        context.TokenGenerator
            .Setup(generator =>
                generator.TryComputeHash(rawToken, out hash))
            .Returns(false);

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                rawToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidRequest));

        context.TokenGenerator.Verify(
            generator =>
                generator.TryComputeHash(rawToken, out hash),
            Times.Once());

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [TestCase(-1)]
    [TestCase(0)]
    public async Task SendAsync_ExpiredToken_ShouldReturnTokenExpired(
        int expirationOffset)
    {
        // Arrange
        TestContextData context = new();

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(expirationOffset));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.TokenExpired));

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("/reset-password")]
    [TestCase("http://scutum.example.test/reset-password")]
    [TestCase("ftp://scutum.example.test/reset-password")]
    [TestCase("https://user:secret@scutum.example.test/reset-password")]
    [TestCase("https://scutum.example.test/reset-password?source=email")]
    [TestCase("https://scutum.example.test/reset-password#existing")]
    [TestCase("https://scutum.example.test/reset-password?")]
    [TestCase("https://scutum.example.test/reset-password#")]
    [TestCase(" https://scutum.example.test/reset-password")]
    [TestCase("https://scutum.example.test/reset-password ")]
    [TestCase("https://scutum.example.test/reset\r\n-password")]
    [TestCase("https://scutum.example.test\\reset-password")]
    public async Task SendAsync_InvalidFrontendUrl_ShouldReturnInvalidConfiguration(
        string frontendUrl)
    {
        // Arrange
        PasswordResetLinkOptions options = CreateValidOptions();

        options.FrontendUrl = frontendUrl;

        TestContextData context = new(options);

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_OversizedFrontendUrl_ShouldReturnInvalidConfiguration()
    {
        // Arrange
        PasswordResetLinkOptions options = CreateValidOptions();

        options.FrontendUrl =
            FrontendUrl + new string('a', 2048);

        TestContextData context = new(options);

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase(" smtp.example.test")]
    [TestCase("smtp.example.test ")]
    [TestCase("https://smtp.example.test")]
    [TestCase("smtp.example.test/path")]
    [TestCase("smtp.example.test:587")]
    public async Task SendAsync_InvalidSmtpHost_ShouldReturnInvalidConfiguration(
        string host)
    {
        // Arrange
        PasswordResetLinkOptions options = CreateValidOptions();

        options.Smtp.Host = host;

        TestContextData context = new(options);

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_OversizedSmtpHost_ShouldReturnInvalidConfiguration()
    {
        // Arrange
        PasswordResetLinkOptions options = CreateValidOptions();

        options.Smtp.Host = new string('a', 254);

        TestContextData context = new(options);

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(65536)]
    [TestCase(int.MaxValue)]
    public async Task SendAsync_InvalidSmtpPort_ShouldReturnInvalidConfiguration(
        int port)
    {
        // Arrange
        PasswordResetLinkOptions options = CreateValidOptions();

        options.Smtp.Port = port;

        TestContextData context = new(options);

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [TestCase("", SmtpPassword)]
    [TestCase(" ", SmtpPassword)]
    [TestCase(SmtpUsername, "")]
    [TestCase(SmtpUsername, " ")]
    public async Task SendAsync_InvalidCredentials_ShouldReturnInvalidConfiguration(
        string username,
        string password)
    {
        // Arrange
        PasswordResetLinkOptions options = CreateValidOptions();

        options.Smtp.Username = username;
        options.Smtp.Password = password;

        TestContextData context = new(options);

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("invalid-address")]
    [TestCase("Sender <no-reply@example.test>")]
    [TestCase("no-reply@example.test,other@example.test")]
    [TestCase(" no-reply@example.test")]
    public async Task SendAsync_InvalidSender_ShouldReturnInvalidConfiguration(
        string senderEmail)
    {
        // Arrange
        PasswordResetLinkOptions options = CreateValidOptions();

        options.Smtp.FromAddress = senderEmail;

        TestContextData context = new(options);

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_MissingConfiguration_ShouldReturnInvalidConfiguration()
    {
        // Arrange
        TestContextData context =
            new(new PasswordResetLinkOptions());

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_RecipientUnavailable_ShouldReturnRecipientUnavailable()
    {
        // Arrange
        TestContextData context = new();

        context.SetupRecipient(
            PasswordResetRecipient.Unavailable());

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.RecipientUnavailable));

        context.VerifyRecipientRead();

        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_DifferentRecipientAccount_ShouldReturnRecipientUnavailable()
    {
        // Arrange
        TestContextData context = new();

        context.SetupRecipient(
            new PasswordResetRecipient(
                true,
                Guid.NewGuid(),
                RecipientEmail));

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.RecipientUnavailable));

        context.VerifyRecipientRead();

        context.Transport.VerifyNoOtherCalls();
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("invalid-address")]
    [TestCase("Recipient <recipient@example.test>")]
    [TestCase("recipient@example.test,other@example.test")]
    [TestCase("recipient@example.test\r\nBcc: other@example.test")]
    public async Task SendAsync_InvalidRecipientEmail_ShouldReturnRecipientUnavailable(
        string recipientEmail)
    {
        // Arrange
        TestContextData context = new();

        context.SetupRecipient(
            new PasswordResetRecipient(
                true,
                AccountId,
                recipientEmail));

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.RecipientUnavailable));

        context.VerifyRecipientRead();

        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_OversizedRecipientEmail_ShouldReturnRecipientUnavailable()
    {
        // Arrange
        TestContextData context = new();

        context.SetupRecipient(
            new PasswordResetRecipient(
                true,
                AccountId,
                new string('a', 255) + "@example.test"));

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.RecipientUnavailable));

        context.VerifyRecipientRead();

        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_TokenExpiresDuringRecipientRead_ShouldReturnTokenExpired()
    {
        // Arrange
        TestContextData context = new();

        DateTimeOffset expiresAt = Now.AddMinutes(30);

        context.Clock
            .SetupSequence(clock => clock.GetUtcNow())
            .Returns(Now)
            .Returns(expiresAt);

        context.SetupActiveRecipient();

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                expiresAt);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.TokenExpired));

        context.VerifyRecipientRead();

        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_ValidRequest_ShouldSendCorrectResetMessage()
    {
        // Arrange
        TestContextData context = new();

        context.SetupActiveRecipient();

        DateTimeOffset expiresAt = Now.AddMinutes(30);

        string capturedSender = string.Empty;
        string capturedRecipient = string.Empty;
        string capturedSubject = string.Empty;
        string capturedBody = string.Empty;
        string capturedUsername = string.Empty;
        string capturedPassword = string.Empty;

        int recipientCount = 0;
        int ccCount = 0;
        int bccCount = 0;
        int attachmentCount = 0;
        int alternateViewCount = 0;

        bool isBodyHtml = true;

        context.Transport
            .Setup(transport => transport.SendAsync(
                It.IsAny<MailMessage>(),
                SmtpHost,
                SmtpPort,
                It.IsAny<NetworkCredential>(),
                CancellationToken.None))
            .Callback<MailMessage, string, int,
                NetworkCredential, CancellationToken>(
                (message, host, port, credentials, token) =>
                {
                    capturedSender =
                        message.From is MailAddress from
                            ? from.Address
                            : string.Empty;

                    recipientCount = message.To.Count;

                    capturedRecipient =
                        recipientCount == 1
                            ? message.To[0].Address
                            : string.Empty;

                    capturedSubject = message.Subject;
                    capturedBody = message.Body;

                    capturedUsername = credentials.UserName;
                    capturedPassword = credentials.Password;

                    ccCount = message.CC.Count;
                    bccCount = message.Bcc.Count;

                    attachmentCount =
                        message.Attachments.Count;

                    alternateViewCount =
                        message.AlternateViews.Count;

                    isBodyHtml = message.IsBodyHtml;
                })
            .ReturnsAsync(
                PasswordResetMailDeliveryResult.Delivered());

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                expiresAt);

        // Assert
        string expectedLink =
            FrontendUrl + "#token=" + ValidToken;

        string expectedExpiration =
            expiresAt.UtcDateTime.ToString(
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture) + " UTC";

        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetLinkDeliveryOutcome.Delivered));

            Assert.That(result.IsSuccessful, Is.True);

            Assert.That(
                capturedSender,
                Is.EqualTo(SenderEmail));

            Assert.That(
                capturedRecipient,
                Is.EqualTo(RecipientEmail));

            Assert.That(
                capturedSubject,
                Is.EqualTo(
                    "SCUTUM - resetovanje lozinke"));

            Assert.That(
                capturedBody,
                Does.Contain(expectedLink));

            Assert.That(
                capturedBody,
                Does.Contain(expectedExpiration));

            Assert.That(
                capturedSubject,
                Does.Not.Contain(ValidToken));

            Assert.That(
                capturedBody,
                Does.Not.Contain(SmtpPassword));

            Assert.That(
                capturedBody,
                Does.Not.Contain(SmtpUsername));

            Assert.That(
                capturedBody,
                Does.Not.Contain(AccountId.ToString()));

            Assert.That(
                capturedUsername,
                Is.EqualTo(SmtpUsername));

            Assert.That(
                capturedPassword,
                Is.EqualTo(SmtpPassword));

            Assert.That(recipientCount, Is.EqualTo(1));
            Assert.That(ccCount, Is.Zero);
            Assert.That(bccCount, Is.Zero);
            Assert.That(attachmentCount, Is.Zero);
            Assert.That(alternateViewCount, Is.Zero);
            Assert.That(isBodyHtml, Is.False);
        });

        context.VerifyRecipientRead();
        context.VerifyTransportCall();
    }

    [TestCase(
        PasswordResetMailDeliveryOutcome.Delivered,
        PasswordResetLinkDeliveryOutcome.Delivered)]
    [TestCase(
        PasswordResetMailDeliveryOutcome.Failed,
        PasswordResetLinkDeliveryOutcome.DeliveryFailed)]
    [TestCase(
        PasswordResetMailDeliveryOutcome.InvalidConfiguration,
        PasswordResetLinkDeliveryOutcome.InvalidConfiguration)]
    [TestCase(
        PasswordResetMailDeliveryOutcome.InvalidMessage,
        PasswordResetLinkDeliveryOutcome.DeliveryFailed)]
    [TestCase(
        PasswordResetMailDeliveryOutcome.TimedOut,
        PasswordResetLinkDeliveryOutcome.TimedOut)]
    [TestCase(
        (PasswordResetMailDeliveryOutcome)999,
        PasswordResetLinkDeliveryOutcome.Failed)]
    public async Task SendAsync_TransportOutcome_ShouldReturnMappedOutcome(
        PasswordResetMailDeliveryOutcome transportOutcome,
        PasswordResetLinkDeliveryOutcome expectedOutcome)
    {
        // Arrange
        TestContextData context = new();

        context.SetupActiveRecipient();

        context.SetupTransport(
            new PasswordResetMailDeliveryResult(
                transportOutcome));

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(expectedOutcome));

        Assert.That(
            result.IsSuccessful,
            Is.EqualTo(
                expectedOutcome ==
                PasswordResetLinkDeliveryOutcome.Delivered));

        context.VerifyRecipientRead();
        context.VerifyTransportCall();
    }

    [Test]
    public async Task SendAsync_RecipientReaderFails_ShouldReturnFailed()
    {
        // Arrange
        TestContextData context = new();

        context.RecipientReader
            .Setup(reader => reader.FindActiveRecipientAsync(
                AccountId,
                CancellationToken.None))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Simulated database failure"));

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.Failed));

        context.VerifyRecipientRead();

        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_TransportFails_ShouldReturnFailed()
    {
        // Arrange
        TestContextData context = new();

        context.SetupActiveRecipient();

        context.Transport
            .Setup(transport => transport.SendAsync(
                It.IsAny<MailMessage>(),
                SmtpHost,
                SmtpPort,
                It.IsAny<NetworkCredential>(),
                CancellationToken.None))
            .ThrowsAsync(
                new SmtpException(
                    "Simulated transport failure"));

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.Failed));

        context.VerifyRecipientRead();
        context.VerifyTransportCall();
    }

    [Test]
    public async Task SendAsync_TransportExceptionContainsSecrets_ShouldLogWithoutSecrets()
    {
        // Arrange
        Mock<ILogger<SmtpPasswordResetLinkSender>> logger =
            new();

        TestContextData context =
            new(CreateValidOptions(), logger.Object);

        context.SetupActiveRecipient();

        string sensitiveMessage =
            $"{ValidToken} {RecipientEmail} " +
            $"{SmtpUsername} {SmtpPassword} " +
            $"{FrontendUrl} {AccountId}";

        context.Transport
            .Setup(transport => transport.SendAsync(
                It.IsAny<MailMessage>(),
                SmtpHost,
                SmtpPort,
                It.IsAny<NetworkCredential>(),
                CancellationToken.None))
            .ThrowsAsync(
                new SmtpException(sensitiveMessage));

        // Act
        PasswordResetLinkDeliveryResult result =
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.Failed));

        int logCount = 0;

        foreach (Moq.IInvocation invocation in logger.Invocations)
        {
            if (invocation.Method.Name != "Log")
            {
                continue;
            }

            logCount++;

            string logMessage =
                invocation.Arguments[2]?.ToString()
                ?? string.Empty;

            Assert.Multiple(() =>
            {
                Assert.That(
                    logMessage,
                    Does.Not.Contain(ValidToken));

                Assert.That(
                    logMessage,
                    Does.Not.Contain(RecipientEmail));

                Assert.That(
                    logMessage,
                    Does.Not.Contain(SmtpUsername));

                Assert.That(
                    logMessage,
                    Does.Not.Contain(SmtpPassword));

                Assert.That(
                    logMessage,
                    Does.Not.Contain(FrontendUrl));

                Assert.That(
                    logMessage,
                    Does.Not.Contain(AccountId.ToString()));

                Assert.That(
                    invocation.Arguments[3],
                    Is.Null);
            });
        }

        Assert.That(logCount, Is.GreaterThan(0));

        context.VerifyTransportCall();
    }

    [Test]
    public async Task SendAsync_PreCancelledRequest_ShouldPropagateCancellation()
    {
        // Arrange
        TestContextData context = new();

        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await context.Sender.SendAsync(
                    AccountId,
                    ValidToken,
                    Now.AddMinutes(30),
                    cancellation.Token);
            });

        context.TokenGenerator.VerifyNoOtherCalls();
        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_CancelledDuringRecipientRead_ShouldPropagateCancellation()
    {
        // Arrange
        TestContextData context = new();

        using CancellationTokenSource cancellation = new();

        CancellationToken token = cancellation.Token;

        context.RecipientReader
            .Setup(reader => reader.FindActiveRecipientAsync(
                AccountId,
                token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromCanceled<PasswordResetRecipient>(
                    token);
            });

        // Act
        bool cancellationPropagated = false;

        try
        {
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30),
                token);
        }
        catch (OperationCanceledException exception)
            when (exception.CancellationToken == token)
        {
            cancellationPropagated = true;
        }

        // Assert
        Assert.That(cancellationPropagated, Is.True);

        context.RecipientReader.Verify(
            reader => reader.FindActiveRecipientAsync(
                AccountId,
                token),
            Times.Once());

        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_CancelledDuringTransport_ShouldPropagateCancellation()
    {
        // Arrange
        TestContextData context = new();

        using CancellationTokenSource cancellation = new();

        CancellationToken token = cancellation.Token;

        context.RecipientReader
            .Setup(reader => reader.FindActiveRecipientAsync(
                AccountId,
                token))
            .ReturnsAsync(
                new PasswordResetRecipient(
                    true,
                    AccountId,
                    RecipientEmail));

        TaskCompletionSource<bool> transportStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        context.Transport
            .Setup(transport => transport.SendAsync(
                It.IsAny<MailMessage>(),
                SmtpHost,
                SmtpPort,
                It.IsAny<NetworkCredential>(),
                token))
            .Returns(async (
                MailMessage message,
                string host,
                int port,
                NetworkCredential credentials,
                CancellationToken receivedToken) =>
            {
                transportStarted.TrySetResult(true);

                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    receivedToken);

                return PasswordResetMailDeliveryResult.Delivered();
            });

        // Act
        Task<PasswordResetLinkDeliveryResult> delivery =
            context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30),
                token);

        bool cancellationPropagated = false;

        try
        {
            Task firstCompleted = await Task.WhenAny(
                    transportStarted.Task,
                    delivery)
                .WaitAsync(TimeSpan.FromSeconds(10));

            Assert.That(
                firstCompleted,
                Is.SameAs(transportStarted.Task));

            await cancellation.CancelAsync();

            try
            {
                await delivery.WaitAsync(
                    TimeSpan.FromSeconds(10));
            }
            catch (OperationCanceledException exception)
                when (exception.CancellationToken == token)
            {
                cancellationPropagated = true;
            }

            // Assert
            Assert.That(cancellationPropagated, Is.True);

            Assert.That(delivery.IsCanceled, Is.True);

            context.Transport.Verify(
                transport => transport.SendAsync(
                    It.IsAny<MailMessage>(),
                    SmtpHost,
                    SmtpPort,
                    It.IsAny<NetworkCredential>(),
                    token),
                Times.Once());

            context.Transport.VerifyNoOtherCalls();
        }
        finally
        {
            await cancellation.CancelAsync();
        }
    }

    [Test]
    public async Task SendAsync_OptionsBindingFails_ShouldReturnInvalidConfiguration()
    {
        // Arrange
        TestContextData context = new();

        Mock<IOptions<PasswordResetLinkOptions>> options =
            new(MockBehavior.Strict);

        options
            .SetupGet(configured => configured.Value)
            .Throws(
                new InvalidOperationException(
                    "Simulated configuration binding failure"));

        SmtpPasswordResetLinkSender sender = new(
            context.RecipientReader.Object,
            context.TokenGenerator.Object,
            options.Object,
            context.Clock.Object,
            context.Transport.Object,
            NullLogger<SmtpPasswordResetLinkSender>.Instance);

        // Act
        PasswordResetLinkDeliveryResult result =
            await sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30));

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetLinkDeliveryOutcome.InvalidConfiguration));

        Assert.That(result.IsSuccessful, Is.False);

        options.VerifyGet(
            configured => configured.Value,
            Times.Once());

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    [Test]
    public async Task SendAsync_RecipientReaderFailsAfterCancellation_ShouldPropagateCancellation()
    {
        // Arrange
        TestContextData context = new();

        using CancellationTokenSource cancellation = new();

        CancellationToken token = cancellation.Token;

        context.RecipientReader
            .Setup(reader => reader.FindActiveRecipientAsync(
                AccountId,
                token))
            .Returns(() =>
            {
                cancellation.Cancel();

                return Task.FromException<PasswordResetRecipient>(
                    new InvalidOperationException(
                        "Simulated database failure during cancellation"));
            });

        // Act
        bool cancellationPropagated = false;

        try
        {
            await context.Sender.SendAsync(
                AccountId,
                ValidToken,
                Now.AddMinutes(30),
                token);
        }
        catch (OperationCanceledException exception)
            when (exception.CancellationToken == token)
        {
            cancellationPropagated = true;
        }

        // Assert
        Assert.That(cancellationPropagated, Is.True);

        context.RecipientReader.Verify(
            reader => reader.FindActiveRecipientAsync(
                AccountId,
                token),
            Times.Once());

        context.RecipientReader.VerifyNoOtherCalls();
        context.Transport.VerifyNoOtherCalls();
    }

    private static PasswordResetLinkOptions CreateValidOptions() =>
        new()
        {
            FrontendUrl = FrontendUrl,

            Smtp = new PasswordResetSmtpOptions
            {
                Host = SmtpHost,
                Port = SmtpPort,
                Username = SmtpUsername,
                Password = SmtpPassword,
                FromAddress = SenderEmail
            }
        };

    private sealed class TestContextData
    {
        public Mock<IPasswordResetRecipientReader> RecipientReader
        {
            get;
        } = new(MockBehavior.Strict);

        public Mock<IResetTokenGenerator> TokenGenerator
        {
            get;
        } = new(MockBehavior.Strict);

        public Mock<TimeProvider> Clock
        {
            get;
        } = new(MockBehavior.Strict);

        public Mock<IPasswordResetMailTransport> Transport
        {
            get;
        } = new(MockBehavior.Strict);

        public SmtpPasswordResetLinkSender Sender
        {
            get;
        }

        public TestContextData()
            : this(CreateValidOptions())
        {
        }

        public TestContextData(
            PasswordResetLinkOptions options)
            : this(
                options,
                NullLogger<SmtpPasswordResetLinkSender>.Instance)
        {
        }

        public TestContextData(
            PasswordResetLinkOptions options,
            ILogger<SmtpPasswordResetLinkSender> logger)
        {
            string hash = new('A', 64);

            TokenGenerator
                .Setup(generator =>
                    generator.TryComputeHash(
                        ValidToken,
                        out hash))
                .Returns(true);

            Clock
                .Setup(clock => clock.GetUtcNow())
                .Returns(Now);

            Sender = new SmtpPasswordResetLinkSender(
                RecipientReader.Object,
                TokenGenerator.Object,
                global::Microsoft.Extensions.Options.Options.Create(options),
                Clock.Object,
                Transport.Object,
                logger);
        }

        public void SetupRecipient(
            PasswordResetRecipient recipient)
        {
            RecipientReader
                .Setup(reader =>
                    reader.FindActiveRecipientAsync(
                        AccountId,
                        CancellationToken.None))
                .ReturnsAsync(recipient);
        }

        public void SetupActiveRecipient()
        {
            SetupRecipient(
                new PasswordResetRecipient(
                    true,
                    AccountId,
                    RecipientEmail));
        }

        public void SetupTransport(
            PasswordResetMailDeliveryResult result)
        {
            Transport
                .Setup(transport => transport.SendAsync(
                    It.IsAny<MailMessage>(),
                    SmtpHost,
                    SmtpPort,
                    It.IsAny<NetworkCredential>(),
                    CancellationToken.None))
                .ReturnsAsync(result);
        }

        public void VerifyRecipientRead()
        {
            RecipientReader.Verify(
                reader =>
                    reader.FindActiveRecipientAsync(
                        AccountId,
                        CancellationToken.None),
                Times.Once());

            RecipientReader.VerifyNoOtherCalls();
        }

        public void VerifyTransportCall()
        {
            Transport.Verify(
                transport => transport.SendAsync(
                    It.IsAny<MailMessage>(),
                    SmtpHost,
                    SmtpPort,
                    It.IsAny<NetworkCredential>(),
                    CancellationToken.None),
                Times.Once());

            Transport.VerifyNoOtherCalls();
        }
    }
}
