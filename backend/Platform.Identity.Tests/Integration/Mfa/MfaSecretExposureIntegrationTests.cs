using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;
using OtpNet;
using Platform.Api.Contracts.Identity;
using Platform.Api.Services.Identity;
using Platform.Audit.Contracts;
using Platform.Identity.Testing;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Services.Audit;
using Microsoft.Net.Http.Headers;
namespace Platform.Identity.Tests.Integration.Mfa;

/// <summary>
/// US-22 (IDN-06): the TOTP secret, the otpauth:// URI, the codes and the ciphertext never reach a log record or an
/// audit draft, and the secret leaves the API only once, in the mfa/enroll response. Every log record of the test
/// host is captured, at every level, with its message, structured values, scopes and exception. Both audit writers
/// are mocks that capture every draft and context; they answer Recorded, or Unavailable to reach the alarm path.
/// </summary>
[NonParallelizable]
[Category("US-22")]
public sealed class MfaSecretExposureIntegrationTests : MfaIntegrationTestBase
{
    private ConcurrentQueue<string> _records = null!;
    private ConcurrentQueue<string> _auditDrafts = null!;
    private bool _auditUnavailable;
    private WebApplicationFactory<Program> _host = null!;
    private HttpClient _client = null!;

    private IReadOnlyList<string> Records => _records.ToArray();
    private IReadOnlyList<string> AuditDrafts => _auditDrafts.ToArray();

    [SetUp]
    public void StartCapturingHost()
    {
        _records = new ConcurrentQueue<string>();
        _auditDrafts = new ConcurrentQueue<string>();
        _auditUnavailable = false;
        var provider = CapturingLoggerProvider(_records).Object;
        var trusted = new Mock<ITrustedAuditWriter>();
        trusted.Setup(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEventDraft, AuditContext, CancellationToken>((draft, context, _) => CaptureAudit(draft, context))
            .Returns(() => new ValueTask<AuditWriteResult>(AuditResult()));
        var transactional = new Mock<ITransactionalAuditWriter>();
        transactional.Setup(w => w.WriteAsync(It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEventDraft, AuditContext, DbTransaction, CancellationToken>(
                (draft, context, _, _) => CaptureAudit(draft, context))
            .Returns(() => new ValueTask<AuditWriteResult>(AuditResult()));

        _host = Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging =>
            {
                logging.AddProvider(provider);
                // A rule for this provider (by its proxy type name) wins over every category rule from appsettings,
                // so nothing is filtered out.
                logging.Services.Configure<LoggerFilterOptions>(options => options.Rules.Add(
                    new LoggerFilterRule(provider.GetType().FullName, null, LogLevel.Trace, null)));
            });
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ITrustedAuditWriter>();
                services.AddSingleton(trusted.Object);
                services.RemoveAll<ITransactionalAuditWriter>();
                services.AddSingleton(transactional.Object);
            });
        });
        _client = _host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    private AuditWriteResult AuditResult() =>
        _auditUnavailable ? AuditWriteResult.Unavailable() : AuditWriteResult.Recorded(Guid.NewGuid());

    // Relaxed escaping: a value is written as it is, so a secret in a draft cannot hide behind \u escapes.
    private static readonly JsonSerializerOptions AuditJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private void CaptureAudit(AuditEventDraft draft, AuditContext context) =>
        _auditDrafts.Enqueue(JsonSerializer.Serialize(new { draft, context }, AuditJson));

    [TearDown]
    public void StopCapturingHost()
    {
        _client.Dispose();
        _host.Dispose();
    }

    // Every MFA step of the criteria: enroll, confirm, verify with success, wrong code, replayed code and the
    // attempt threshold. Both captures are checked too, otherwise an empty capture would always pass.
    [Test]
    public async Task MfaFlow_EveryStep_LogsAndAuditDraftsHaveNoSecretUriCodeOrCiphertext()
    {
        // Arrange
        const string email = "mfa-exposure-logs@platform.com";
        var user = await UserTestData.AddAsync(Factory, email, Password);
        var session = await LoginTokenAsync(email);

        // Act
        var enroll = await PostAsync("/api/auth/mfa/enroll", session, new { Password });
        var uri = (await enroll.Content.ReadFromJsonAsync<MfaEnrollResponse>())!.Uri;
        var secret = SecretFrom(uri);
        var pendingCiphertext = (await GetCredentialsAsync(user.Id))!.PendingTotpSecretCiphertext!;
        var confirmCode = MfaTestData.CurrentCode(secret);
        var confirm = await PostAsync("/api/auth/mfa/enroll/confirm", session, new { Code = confirmCode });
        var ciphertext = (await GetCredentialsAsync(user.Id))!.TotpSecretCiphertext!;

        var verifyCode = MfaTestData.NextCode(secret);
        var verified = await PostAsync("/api/auth/mfa/verify", await LoginTokenAsync(email), new { Code = verifyCode });
        var replayed = await PostAsync("/api/auth/mfa/verify", await LoginTokenAsync(email), new { Code = verifyCode });

        var wrongCode = MfaTestData.WrongCode(secret);
        var pending = await LoginTokenAsync(email);
        var wrong = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < MaxFailedAttempts; attempt++)
            wrong.Add((await PostAsync("/api/auth/mfa/verify", pending, new { Code = wrongCode })).StatusCode);

        // Assert
        Assert.That(enroll.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(verified.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(replayed.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(wrong, Is.All.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await GetCredentialsAsync(user.Id))!.MfaLockedUntil, Is.Not.Null, "the threshold was reached");

        var records = Records;
        Assert.That(records.Any(r => r.Contains("/api/auth/mfa/verify")), Is.True,
            "the capture sees the request logs of the MFA routes");
        Assert.That(records, Has.None.Contains(secret), "Base32 secret");
        Assert.That(records, Has.None.Contains("otpauth://"), "otpauth:// URI");
        Assert.That(records, Has.None.Contains(pendingCiphertext), "pending ciphertext");
        Assert.That(records, Has.None.Contains(ciphertext), "ciphertext");
        foreach (var code in new[] { confirmCode, verifyCode, wrongCode })
            Assert.That(records.Where(r => ContainsCode(r, code)), Is.Empty, $"TOTP code {code}");

        // AUD-03: what the MFA flow hands to Audit (auth.mfa.* from IdentityAuditProducer), through both writers.
        var drafts = AuditDrafts;
        Assert.That(drafts.Any(d => d.Contains("auth.mfa.enabled")) && drafts.Any(d => d.Contains("auth.mfa.verified")),
            Is.True, "the capture sees the MFA audit drafts");
        Assert.That(drafts, Has.None.Contains(secret), "audit: Base32 secret");
        Assert.That(drafts, Has.None.Contains("otpauth://"), "audit: otpauth:// URI");
        Assert.That(drafts, Has.None.Contains(pendingCiphertext), "audit: pending ciphertext");
        Assert.That(drafts, Has.None.Contains(ciphertext), "audit: ciphertext");
        foreach (var code in new[] { confirmCode, verifyCode, wrongCode })
            Assert.That(drafts.Where(d => ContainsCode(d, code)), Is.Empty, $"audit: TOTP code {code}");
    }

    // AUD-03: when Audit cannot record, IdentityAuditProducer writes a technical alarm to the log. The alarm must
    // fire, and neither it nor anything else in the log may carry the secret, the code or the ciphertext.
    [Test]
    public async Task MfaFlow_AuditUnavailable_LogsAlarm_AndNoSecretCodeOrCiphertext()
    {
        // Arrange
        const string email = "mfa-exposure-audit-down@platform.com";
        var user = await UserTestData.AddAsync(Factory, email, Password);
        var session = await LoginTokenAsync(email);
        var secret = SecretFrom((await (await PostAsync("/api/auth/mfa/enroll", session, new { Password }))
            .Content.ReadFromJsonAsync<MfaEnrollResponse>())!.Uri);
        await PostAsync("/api/auth/mfa/enroll/confirm", session, new { Code = MfaTestData.CurrentCode(secret) });
        var ciphertext = (await GetCredentialsAsync(user.Id))!.TotpSecretCiphertext!;
        var pending = await LoginTokenAsync(email);
        var wrongCode = MfaTestData.WrongCode(secret);
        var verifyCode = MfaTestData.NextCode(secret);
        _auditUnavailable = true;

        // Act
        var wrong = await PostAsync("/api/auth/mfa/verify", pending, new { Code = wrongCode });
        var verify = await PostAsync("/api/auth/mfa/verify", pending, new { Code = verifyCode });

        // Assert
        Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "a refusal stays a refusal");
        Assert.That(verify.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), "no success without audit");
        var records = Records;
        Assert.That(records.Count(r => r.Contains("Audit write failed")), Is.GreaterThanOrEqualTo(2),
            "the alarm is logged for the refusal and for the success");
        Assert.That(records, Has.None.Contains(secret).And.None.Contains("otpauth://").And.None.Contains(ciphertext));
        Assert.That(records.Where(r => ContainsCode(r, wrongCode) || ContainsCode(r, verifyCode)), Is.Empty);
    }

    // Negative control: the check itself finds a leak, so the test above cannot pass by not looking.
    [Test]
    public void LogCapture_RecordWithTheSecretInAStructuredValue_IsFound()
    {
        // Arrange
        var secret = Base32Encoding.ToString(KeyGeneration.GenerateRandomKey(20));
        var logger = _host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("US22.Control");

        // Act
        logger.LogDebug("Enrollment for {Uri}", $"otpauth://totp/x?secret={secret}");

        // Assert
        Assert.That(Records, Has.Some.Contains(secret));
        Assert.That(Records, Has.Some.Contains("otpauth://"));
    }

    // MVC logs action arguments with ToString() at Trace level; a record would print the code and the URI.
    [Test]
    public void MfaContracts_ToString_HideCodeAndUri()
    {
        // Arrange
        var request = new MfaVerifyRequest("375532");
        var response = new MfaEnrollResponse("otpauth://totp/SecurityLab:x?secret=JBSWY3DPEHPK3PXP");

        // Act
        var text = $"{request} {response}";

        // Assert
        Assert.That(text, Does.Not.Contain("375532").And.Not.Contain("otpauth://").And.Not.Contain("JBSWY3DPEHPK3PXP"));
        Assert.That(request.Code, Is.EqualTo("375532"), "only the text form is hidden, not the value");
    }

    // The secret leaves the API once, in the enroll response; no response ever carries the ciphertext.
    [Test]
    public async Task MfaFlow_EnrollThenConfirmVerifyMeAndSessions_OnlyEnrollResponseHasSecret_AndNoneHasCiphertext()
    {
        // Arrange
        const string email = "mfa-exposure-responses@platform.com";
        var user = await UserTestData.AddAsync(Factory, email, Password);
        var session = await LoginTokenAsync(email);

        // Act
        var enroll = await PostAsync("/api/auth/mfa/enroll", session, new { Password });
        var enrollText = await TextOf(enroll);
        var secret = SecretFrom((await enroll.Content.ReadFromJsonAsync<MfaEnrollResponse>())!.Uri);
        var pendingCiphertext = (await GetCredentialsAsync(user.Id))!.PendingTotpSecretCiphertext!;
        var confirmCode = MfaTestData.CurrentCode(secret);
        var confirm = await PostAsync("/api/auth/mfa/enroll/confirm", session, new { Code = confirmCode });
        var ciphertext = (await GetCredentialsAsync(user.Id))!.TotpSecretCiphertext!;

        var verifyCode = MfaTestData.NextCode(secret);
        var verify = await PostAsync("/api/auth/mfa/verify", await LoginTokenAsync(email), new { Code = verifyCode });
        var active = SessionTokenFrom(verify);
        var me = await GetAsync("/api/auth/me", active);
        var sessions = await GetAsync("/api/auth/sessions", active);
        var replayed = await PostAsync("/api/auth/mfa/verify", await LoginTokenAsync(email), new { Code = verifyCode });

        // Assert
        Assert.That(enroll.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(enrollText, Does.Contain(secret), "the enroll response hands out the secret once");
        Assert.That(enrollText, Does.Not.Contain(pendingCiphertext), "enroll: ciphertext");
        var later = new Dictionary<string, HttpResponseMessage>
        {
            ["confirm"] = confirm, ["verify"] = verify, ["me"] = me, ["sessions"] = sessions, ["replayed verify"] = replayed
        };
        Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(verify.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(me.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(sessions.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var (name, response) in later)
        {
            var text = await TextOf(response);
            Assert.That(text, Does.Not.Contain(secret), $"{name}: secret");
            Assert.That(text, Does.Not.Contain("otpauth://"), $"{name}: otpauth:// URI");
            Assert.That(text, Does.Not.Contain(pendingCiphertext).And.Not.Contain(ciphertext), $"{name}: ciphertext");
            Assert.That(ContainsCode(text, confirmCode) || ContainsCode(text, verifyCode), Is.False, $"{name}: code");
        }
    }

    // A refused confirm (wrong code) and a second enroll on an active MFA do not hand out a secret either.
    [Test]
    public async Task MfaFlow_WrongConfirmCodeThenSecondEnroll_ResponsesHaveNoSecretOrCode()
    {
        // Arrange
        const string email = "mfa-exposure-refused@platform.com";
        await UserTestData.AddAsync(Factory, email, Password);
        var session = await LoginTokenAsync(email);
        var enroll = await PostAsync("/api/auth/mfa/enroll", session, new { Password });
        var secret = SecretFrom((await enroll.Content.ReadFromJsonAsync<MfaEnrollResponse>())!.Uri);

        // Act
        var wrongCode = MfaTestData.WrongCode(secret);
        var refused = await PostAsync("/api/auth/mfa/enroll/confirm", session, new { Code = wrongCode });
        var confirmed = await PostAsync("/api/auth/mfa/enroll/confirm", session, new { Code = MfaTestData.CurrentCode(secret) });
        // IDN-11: turning MFA on rotates the session, so the old cookie is rejected and the next request uses the new one.
        var second = await PostAsync("/api/auth/mfa/enroll", RotatedSession(confirmed), new { Password });

        // Assert
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        foreach (var response in new[] { refused, second })
        {
            var text = await TextOf(response);
            Assert.That(text, Does.Not.Contain(secret).And.Not.Contain("otpauth://"));
            Assert.That(ContainsCode(text, wrongCode), Is.False);
        }
    }

    // US-15: every POST carries a CSRF pair. A pair is bound to the session it was issued for, and these tests use
    // several session cookies, so the login gets a pair without a session and each POST one for its own session.
    private async Task<string> LoginTokenAsync(string email)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { Email = email, Password })
        };
        (await CsrfPair.FetchAsync(_client)).ApplyTo(request);
        var response = await _client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return SessionTokenFrom(response);
    }

    private async Task<HttpResponseMessage> PostAsync(string url, string rawToken, object? body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        (await CsrfPair.FetchAsync(_client, rawToken)).ApplyTo(request, rawToken);
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> GetAsync(string url, string rawToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={rawToken}");
        return await _client.SendAsync(request);
    }

    /// <summary>Headers and body: a secret in a header (for example a cookie) is an exposure too.</summary>
    private static async Task<string> TextOf(HttpResponseMessage response) =>
        string.Join('\n', response.Headers.Concat(response.Content.Headers)
            .Select(header => $"{header.Key}: {string.Join(", ", header.Value)}"))
        + '\n' + await response.Content.ReadAsStringAsync();

    private static string RotatedSession(HttpResponseMessage response) =>
        response.Headers.GetValues("Set-Cookie")
            .Select(value => SetCookieHeaderValue.Parse(value))
            .Single(cookie => cookie.Name == SessionCookie.Name).Value.ToString();

    private static string SecretFrom(string uri) => HttpUtility.ParseQueryString(new Uri(uri).Query)["secret"]!;

    /// <summary>
    /// The code as a value of its own: not part of a longer run of digits or hex characters, as in trace IDs,
    /// GUIDs or ticks, where six given digits can appear by chance.
    /// </summary>
    private static bool ContainsCode(string text, string code) =>
        Regex.IsMatch(text, $"(?<![0-9A-Fa-f]){code}(?![0-9A-Fa-f])");

    /// <summary>
    /// A mocked logger provider: every logger it creates records each call as text (category, message, structured
    /// values, scopes and exception) into <paramref name="records"/>.
    /// </summary>
    private static Mock<ILoggerProvider> CapturingLoggerProvider(ConcurrentQueue<string> records)
    {
        var provider = new Mock<ILoggerProvider>();
        IExternalScopeProvider scopes = new LoggerExternalScopeProvider();
        provider.As<ISupportExternalScope>()
            .Setup(p => p.SetScopeProvider(It.IsAny<IExternalScopeProvider>()))
            .Callback<IExternalScopeProvider>(scopeProvider => scopes = scopeProvider);
        provider.Setup(p => p.CreateLogger(It.IsAny<string>())).Returns<string>(category =>
        {
            var logger = new Mock<ILogger>();
            logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
            logger.Setup(l => l.BeginScope(It.IsAny<It.IsAnyType>()))
                .Returns(new InvocationFunc(call => scopes.Push(call.Arguments[0])));
            logger.Setup(l => l.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(),
                    It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
                .Callback(new InvocationAction(call =>
                {
                    var (state, exception) = (call.Arguments[2], call.Arguments[3] as Exception);
                    // ILogger.Log always passes a formatter; without one the capture could not read the message,
                    // so the test fails loudly instead of recording an empty line.
                    if (call.Arguments[4] is not Delegate formatter)
                        throw new InvalidOperationException("ILogger.Log was called without a formatter.");
                    var message = formatter.DynamicInvoke(state, exception);
                    var record = new StringBuilder()
                        .Append(call.Arguments[0]).Append(' ').Append(category).Append(' ').Append(call.Arguments[1])
                        .Append(": ").AppendLine(message?.ToString());
                    AppendValues(record, state);
                    scopes.ForEachScope((scope, text) => AppendValues(text.Append("scope: "), scope), record);
                    if (exception is not null)
                        record.AppendLine(exception.ToString());
                    records.Enqueue(record.ToString());
                }));
            return logger.Object;
        });
        return provider;
    }

    private static void AppendValues(StringBuilder record, object? state)
    {
        if (state is IEnumerable<KeyValuePair<string, object?>> values)
            foreach (var (key, value) in values)
                record.Append(key).Append('=').Append(value).AppendLine();
        else
            record.Append(state).AppendLine();
    }
}
