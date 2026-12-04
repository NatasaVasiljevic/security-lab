using System.Net;
using System.Net.Mail;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.PasswordReset;
using SmtpClient = MailKit.Net.Smtp.SmtpClient;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class SmtpPasswordResetTlsAuthenticationTests
{
    private const string Host = "127.0.0.1";
    private const string Username = "smtp-test-user";
    private const string Password = "smtp-test-password";
    private const string MessageMarker = "SCUTUM-RESET-TLS-TEST";

    public enum ServerScenario
    {
        UntrustedCertificate,
        WrongCertificateName,
        AuthenticationUnavailable,
        AuthenticationRejected,
        SuccessfulDelivery,
        DisconnectAfterDelivery,
        MessageWithAdditionalHeaders
    }

    [TestCase(ServerScenario.UntrustedCertificate)]
    [TestCase(ServerScenario.WrongCertificateName)]
    [TestCase(ServerScenario.AuthenticationUnavailable)]
    [TestCase(ServerScenario.AuthenticationRejected)]
    public async Task SendAsync_UnsafeServer_ShouldReturnFailed(
        ServerScenario scenario)
    {
        // Arrange
        using TestCertificateAuthority authority = new();

        using X509Certificate2 certificate =
            authority.CreateServerCertificate(
                scenario == ServerScenario.WrongCertificateName);

        using TcpListener listener =
            new(IPAddress.Loopback, 0);

        listener.Start();

        using CancellationTokenSource deadline =
            new(TimeSpan.FromSeconds(15));

        Task<SmtpObservation> server = ServeAsync(
            listener,
            certificate,
            scenario,
            deadline.Token);

        Mock<ILogger<SmtpPasswordResetMailTransport>> logger =
            new();

        SmtpPasswordResetMailTransport transport =
            scenario == ServerScenario.UntrustedCertificate
                ? new SmtpPasswordResetMailTransport(logger.Object)
                : CreateTrustedTransport(authority.Root, logger.Object);

        using MailMessage message = CreateMessage();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                Host,
                GetPort(listener),
                CreateCredentials(),
                deadline.Token);

        SmtpObservation observation = await server;

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetMailDeliveryOutcome.Failed));

            Assert.That(result.IsSuccessful, Is.False);
            Assert.That(observation.StartTlsSeen, Is.True);
            Assert.That(observation.CleartextSensitiveCommandSeen, Is.False);
            Assert.That(observation.MailCommandSeen, Is.False);
            Assert.That(observation.MessageAccepted, Is.False);
            Assert.That(deadline.IsCancellationRequested, Is.False);

            if (scenario is ServerScenario.UntrustedCertificate
                or ServerScenario.WrongCertificateName)
            {
                Assert.That(observation.AuthenticationSeen, Is.False);
            }

            if (scenario == ServerScenario.AuthenticationUnavailable)
            {
                Assert.That(observation.SecureEhloSeen, Is.True);
                Assert.That(observation.AuthenticationSeen, Is.False);
            }

            if (scenario == ServerScenario.AuthenticationRejected)
            {
                Assert.That(observation.SecureEhloSeen, Is.True);
                Assert.That(observation.AuthenticationSeen, Is.True);
                Assert.That(observation.AuthenticationAccepted, Is.False);
            }
        });

        AssertSafeLogs(logger);
    }

    [TestCase(ServerScenario.SuccessfulDelivery)]
    [TestCase(ServerScenario.DisconnectAfterDelivery)]
    [TestCase(ServerScenario.MessageWithAdditionalHeaders)]
    public async Task SendAsync_TrustedAuthenticatedServer_ShouldReturnDelivered(
        ServerScenario scenario)
    {
        // Arrange
        using TestCertificateAuthority authority = new();

        using X509Certificate2 certificate =
            authority.CreateServerCertificate(
                wrongName: false);

        using TcpListener listener =
            new(IPAddress.Loopback, 0);

        listener.Start();

        using CancellationTokenSource deadline =
            new(TimeSpan.FromSeconds(15));

        Task<SmtpObservation> server = ServeAsync(
            listener,
            certificate,
            scenario,
            deadline.Token);

        SmtpPasswordResetMailTransport transport =
            CreateTrustedTransport(
                authority.Root,
                NullLogger<SmtpPasswordResetMailTransport>.Instance);

        using MailMessage message = CreateMessage();

        if (scenario == ServerScenario.MessageWithAdditionalHeaders)
        {
            message.Headers.Add(
                "X-Reset-Test",
                "UNEXPECTED-HEADER-MARKER");

            message.ReplyToList.Add(
                "unexpected-reply@example.test");

            message.Sender =
                new MailAddress("unexpected-sender@example.test");
        }

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                Host,
                GetPort(listener),
                CreateCredentials(),
                deadline.Token);

        SmtpObservation observation = await server;

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetMailDeliveryOutcome.Delivered));

            Assert.That(result.IsSuccessful, Is.True);
            Assert.That(observation.StartTlsSeen, Is.True);
            Assert.That(observation.TlsEstablished, Is.True);
            Assert.That(observation.SecureEhloSeen, Is.True);
            Assert.That(observation.AuthenticationSeen, Is.True);
            Assert.That(observation.AuthenticationAccepted, Is.True);
            Assert.That(observation.MailCommandSeen, Is.True);
            Assert.That(observation.MessageAccepted, Is.True);
            Assert.That(observation.MessageMarkerSeen, Is.True);
            Assert.That(observation.CleartextSensitiveCommandSeen, Is.False);
            Assert.That(observation.MailBeforeAuthentication, Is.False);

            Assert.That(
                observation.RecipientCommandCount,
                Is.EqualTo(1));

            Assert.That(
                observation.ExpectedRecipientSeen,
                Is.True);

            Assert.That(
                observation.UnexpectedRecipientSeen,
                Is.False);

            Assert.That(
                observation.UnexpectedMessageMetadataSeen,
                Is.False);

            Assert.That(deadline.IsCancellationRequested, Is.False);
        });
    }

    private static SmtpPasswordResetMailTransport CreateTrustedTransport(
        X509Certificate2 root,
        ILogger<SmtpPasswordResetMailTransport> logger)
    {
        return new SmtpPasswordResetMailTransport(
            logger,
            () =>
            {
                SmtpClient client = new();

                client.ServerCertificateValidationCallback =
                    (_, certificate, _, errors) =>
                    {
                        if (certificate is not X509Certificate presented)
                        {
                            return false;
                        }

                        if ((errors & ~SslPolicyErrors.RemoteCertificateChainErrors)
                            != SslPolicyErrors.None)
                        {
                            return false;
                        }

                        using X509Certificate2 leaf =
                            X509CertificateLoader.LoadCertificate(
                                presented.Export(
                                    X509ContentType.Cert));

                        using X509Chain chain = new();

                        chain.ChainPolicy.TrustMode =
                            X509ChainTrustMode.CustomRootTrust;

                        chain.ChainPolicy.CustomTrustStore.Add(root);

                        chain.ChainPolicy.RevocationMode =
                            X509RevocationMode.NoCheck;

                        chain.ChainPolicy.VerificationFlags =
                            X509VerificationFlags.NoFlag;

                        chain.ChainPolicy.ApplicationPolicy.Add(
                            new Oid("1.3.6.1.5.5.7.3.1"));

                        return chain.Build(leaf);
                    };

                return client;
            });
    }

    private static async Task<SmtpObservation> ServeAsync(
        TcpListener listener,
        X509Certificate2 certificate,
        ServerScenario scenario,
        CancellationToken cancellationToken)
    {
        SmtpObservation observation = new();

        using TcpClient connection =
            await listener.AcceptTcpClientAsync(
                cancellationToken);

        using NetworkStream network =
            connection.GetStream();

        using StreamReader reader =
            CreateReader(network);

        using StreamWriter writer =
            CreateWriter(network);

        await writer.WriteLineAsync(
            "220 localhost ESMTP test server");

        string greeting =
            await ReadAsync(reader, cancellationToken);

        if (!greeting.StartsWith(
                "EHLO ",
                StringComparison.OrdinalIgnoreCase))
        {
            observation.CleartextSensitiveCommandSeen =
                IsSensitiveCommand(greeting);

            return observation;
        }

        await writer.WriteLineAsync("250-localhost");
        await writer.WriteLineAsync("250-STARTTLS");
        await writer.WriteLineAsync("250 AUTH PLAIN");

        string command =
            await ReadAsync(reader, cancellationToken);

        observation.StartTlsSeen =
            command.Equals(
                "STARTTLS",
                StringComparison.OrdinalIgnoreCase);

        if (!observation.StartTlsSeen)
        {
            observation.CleartextSensitiveCommandSeen =
                IsSensitiveCommand(command);

            return observation;
        }

        await writer.WriteLineAsync(
            "220 Ready to start TLS");

        using SslStream secureStream =
            new(network, leaveInnerStreamOpen: true);

        try
        {
            await secureStream.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,

                    ClientCertificateRequired = false,

                    EnabledSslProtocols =
                        SslProtocols.Tls12 |
                        SslProtocols.Tls13,

                    CertificateRevocationCheckMode =
                        X509RevocationMode.NoCheck
                },
                cancellationToken);

            observation.TlsEstablished = true;
        }
        catch (AuthenticationException)
        {
            return observation;
        }
        catch (IOException)
        {
            return observation;
        }

        using StreamReader secureReader =
            CreateReader(secureStream);

        using StreamWriter secureWriter =
            CreateWriter(secureStream);

        try
        {
            await HandleSecureSessionAsync(
                secureReader,
                secureWriter,
                scenario,
                observation,
                cancellationToken);
        }
        catch (IOException)
            when (scenario is ServerScenario.UntrustedCertificate
                or ServerScenario.WrongCertificateName)
        {
            // The client may close the connection after
            // rejecting the TLS certificate.
        }

        return observation;
    }

    private static async Task HandleSecureSessionAsync(
        StreamReader reader,
        StreamWriter writer,
        ServerScenario scenario,
        SmtpObservation observation,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            string command =
                await ReadAsync(reader, cancellationToken);

            if (command.Length == 0)
            {
                return;
            }

            if (command.StartsWith(
                    "EHLO ",
                    StringComparison.OrdinalIgnoreCase))
            {
                observation.SecureEhloSeen = true;

                if (scenario ==
                    ServerScenario.AuthenticationUnavailable)
                {
                    await writer.WriteLineAsync(
                        "250 localhost");
                }
                else
                {
                    await writer.WriteLineAsync(
                        "250-localhost");

                    await writer.WriteLineAsync(
                        "250 AUTH PLAIN");
                }

                continue;
            }

            if (command.StartsWith(
                    "AUTH PLAIN",
                    StringComparison.OrdinalIgnoreCase))
            {
                observation.AuthenticationSeen = true;

                string payload =
                    command.Length > "AUTH PLAIN".Length
                        ? command["AUTH PLAIN".Length..].Trim()
                        : string.Empty;

                if (payload.Length == 0)
                {
                    await writer.WriteLineAsync("334 ");

                    payload =
                        await ReadAsync(
                            reader,
                            cancellationToken);
                }

                string expectedPayload =
                    Convert.ToBase64String(
                        Encoding.UTF8.GetBytes(
                            $"\0{Username}\0{Password}"));

                if (scenario ==
                    ServerScenario.AuthenticationRejected ||
                    !string.Equals(
                        payload,
                        expectedPayload,
                        StringComparison.Ordinal))
                {
                    await writer.WriteLineAsync(
                        "535 5.7.8 Authentication rejected");

                    continue;
                }

                observation.AuthenticationAccepted = true;

                await writer.WriteLineAsync(
                    "235 2.7.0 Authentication successful");

                continue;
            }

            if (command.StartsWith(
                    "MAIL FROM:",
                    StringComparison.OrdinalIgnoreCase))
            {
                observation.MailCommandSeen = true;

                if (!observation.AuthenticationAccepted)
                {
                    observation.MailBeforeAuthentication = true;

                    await writer.WriteLineAsync(
                        "530 Authentication required");

                    continue;
                }

                await writer.WriteLineAsync(
                    "250 Sender accepted");

                continue;
            }

            if (command.StartsWith(
                    "RCPT TO:",
                    StringComparison.OrdinalIgnoreCase))
            {
                observation.RecipientCommandCount++;

                if (command.Equals(
                        "RCPT TO:<recipient@example.test>",
                        StringComparison.OrdinalIgnoreCase))
                {
                    observation.ExpectedRecipientSeen = true;
                }
                else
                {
                    observation.UnexpectedRecipientSeen = true;
                }

                await writer.WriteLineAsync(
                    "250 Recipient accepted");

                continue;
            }

            if (command.Equals(
                    "DATA",
                    StringComparison.OrdinalIgnoreCase))
            {
                if (!observation.AuthenticationAccepted)
                {
                    observation.MailBeforeAuthentication = true;

                    await writer.WriteLineAsync(
                        "530 Authentication required");

                    continue;
                }

                await writer.WriteLineAsync(
                    "354 End data with a period");

                bool completed =
                    await ReceiveMessageAsync(
                        reader,
                        observation,
                        cancellationToken);

                if (!completed)
                {
                    return;
                }

                await writer.WriteLineAsync(
                    "250 2.0.0 Message accepted");

                observation.MessageAccepted = true;

                if (scenario ==
                    ServerScenario.DisconnectAfterDelivery)
                {
                    return;
                }

                continue;
            }

            if (command.Equals(
                    "QUIT",
                    StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteLineAsync(
                    "221 Closing connection");

                return;
            }

            await writer.WriteLineAsync(
                "500 Unsupported command");
        }
    }

    private static async Task<bool> ReceiveMessageAsync(
        StreamReader reader,
        SmtpObservation observation,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            string? line =
                await reader.ReadLineAsync(
                    cancellationToken);

            if (line is not string content)
            {
                return false;
            }

            if (content == ".")
            {
                return true;
            }

            if (content.Contains(
                    MessageMarker,
                    StringComparison.Ordinal))
            {
                observation.MessageMarkerSeen = true;
            }

            if (content.Contains(
                    "UNEXPECTED-HEADER-MARKER",
                    StringComparison.OrdinalIgnoreCase) ||
                content.Contains(
                    "unexpected-reply@example.test",
                    StringComparison.OrdinalIgnoreCase) ||
                content.Contains(
                    "unexpected-sender@example.test",
                    StringComparison.OrdinalIgnoreCase) ||
                content.StartsWith(
                    "X-Reset-Test:",
                    StringComparison.OrdinalIgnoreCase))
            {
                observation.UnexpectedMessageMetadataSeen = true;
            }
        }

        return false;
    }

    private static bool IsSensitiveCommand(string command)
    {
        return command.StartsWith(
                   "AUTH ",
                   StringComparison.OrdinalIgnoreCase)
               || command.StartsWith(
                   "MAIL FROM:",
                   StringComparison.OrdinalIgnoreCase)
               || command.StartsWith(
                   "RCPT TO:",
                   StringComparison.OrdinalIgnoreCase)
               || command.Equals(
                   "DATA",
                   StringComparison.OrdinalIgnoreCase)
               || command.Contains(
                   Username,
                   StringComparison.Ordinal)
               || command.Contains(
                   Password,
                   StringComparison.Ordinal)
               || command.Contains(
                   MessageMarker,
                   StringComparison.Ordinal);
    }

    private static void AssertSafeLogs(
        Mock<ILogger<SmtpPasswordResetMailTransport>> logger)
    {
        Assert.That(logger.Invocations, Is.Not.Empty);

        foreach (Moq.IInvocation invocation
                 in logger.Invocations)
        {
            if (invocation.Method.Name != "Log")
            {
                continue;
            }

            string message =
                invocation.Arguments[2]?.ToString()
                ?? string.Empty;

            Assert.Multiple(() =>
            {
                Assert.That(
                    message,
                    Does.Not.Contain(Username));

                Assert.That(
                    message,
                    Does.Not.Contain(Password));

                Assert.That(
                    message,
                    Does.Not.Contain(MessageMarker));

                Assert.That(
                    message,
                    Does.Not.Contain(
                        "recipient@example.test"));

                Assert.That(
                    invocation.Arguments[3],
                    Is.Null);
            });
        }
    }

    private static StreamReader CreateReader(
        Stream stream) =>
        new(
            stream,
            Encoding.ASCII,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 1024,
            leaveOpen: true);

    private static StreamWriter CreateWriter(
        Stream stream) =>
        new(
            stream,
            Encoding.ASCII,
            bufferSize: 1024,
            leaveOpen: true)
        {
            NewLine = "\r\n",
            AutoFlush = true
        };

    private static async Task<string> ReadAsync(
        StreamReader reader,
        CancellationToken cancellationToken) =>
        await reader.ReadLineAsync(cancellationToken)
        ?? string.Empty;

    private static int GetPort(TcpListener listener) =>
        ((IPEndPoint)listener.LocalEndpoint).Port;

    private static NetworkCredential CreateCredentials() =>
        new(Username, Password);

    private static MailMessage CreateMessage() =>
        new(
            "no-reply@example.test",
            "recipient@example.test")
        {
            Subject = "SCUTUM TLS test",
            Body = MessageMarker,
            IsBodyHtml = false
        };

    private sealed class SmtpObservation
    {
        public bool StartTlsSeen { get; set; }

        public bool TlsEstablished { get; set; }

        public bool SecureEhloSeen { get; set; }

        public bool CleartextSensitiveCommandSeen { get; set; }

        public bool AuthenticationSeen { get; set; }

        public bool AuthenticationAccepted { get; set; }

        public bool MailCommandSeen { get; set; }

        public bool MailBeforeAuthentication { get; set; }

        public bool MessageAccepted { get; set; }

        public bool MessageMarkerSeen { get; set; }

        public int RecipientCommandCount { get; set; }

        public bool ExpectedRecipientSeen { get; set; }

        public bool UnexpectedRecipientSeen { get; set; }

        public bool UnexpectedMessageMetadataSeen { get; set; }
    }

    private sealed class TestCertificateAuthority
        : IDisposable
    {
        private readonly RSA rootKey = RSA.Create(2048);

        public X509Certificate2 Root { get; }

        public TestCertificateAuthority()
        {
            CertificateRequest request = new(
                $"CN=SCUTUM-Test-CA-{Guid.NewGuid():N}",
                rootKey,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);

            request.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(
                    true, false, 0, true));

            request.CertificateExtensions.Add(
                new X509KeyUsageExtension(
                    X509KeyUsageFlags.KeyCertSign |
                    X509KeyUsageFlags.CrlSign,
                    true));

            request.CertificateExtensions.Add(
                new X509SubjectKeyIdentifierExtension(
                    request.PublicKey,
                    false));

            Root = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddMinutes(30));
        }

        public X509Certificate2 CreateServerCertificate(
            bool wrongName)
        {
            using RSA serverKey = RSA.Create(2048);

            CertificateRequest request = new(
                "CN=SCUTUM-SMTP-Test",
                serverKey,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);

            request.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(
                    false, false, 0, true));

            request.CertificateExtensions.Add(
                new X509KeyUsageExtension(
                    X509KeyUsageFlags.DigitalSignature |
                    X509KeyUsageFlags.KeyEncipherment,
                    true));

            OidCollection usages = new()
            {
                new Oid("1.3.6.1.5.5.7.3.1")
            };

            request.CertificateExtensions.Add(
                new X509EnhancedKeyUsageExtension(
                    usages, false));

            SubjectAlternativeNameBuilder names = new();

            if (wrongName)
            {
                names.AddDnsName("wrong.example.test");
            }
            else
            {
                names.AddDnsName("localhost");
                names.AddIpAddress(IPAddress.Loopback);
            }

            request.CertificateExtensions.Add(
                names.Build());

            using X509Certificate2 signed =
                request.Create(
                    Root,
                    DateTimeOffset.UtcNow.AddMinutes(-1),
                    DateTimeOffset.UtcNow.AddMinutes(10),
                    RandomNumberGenerator.GetBytes(16));

            using X509Certificate2 withKey =
                signed.CopyWithPrivateKey(serverKey);

            string exportPassword =
                Convert.ToBase64String(
                    RandomNumberGenerator.GetBytes(32));

            byte[] pfx =
                withKey.Export(
                    X509ContentType.Pkcs12,
                    exportPassword);

            try
            {
                return X509CertificateLoader.LoadPkcs12(
                    pfx,
                    exportPassword,
                    X509KeyStorageFlags.UserKeySet);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
        }

        public void Dispose()
        {
            Root.Dispose();
            rootKey.Dispose();
        }
    }
}
