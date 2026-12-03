using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Platform.Api.Modules.Administration.Api;

namespace Platform.Coursework.Tests;

[TestFixture]
public sealed class AdministrationBodyLimitTests
{
    [TestCase(1024, 2048, HttpStatusCode.RequestEntityTooLarge, "Production")]
    [TestCase(1024, 2048, HttpStatusCode.RequestEntityTooLarge, "Development")]
    [TestCase(32 * 1024, 16 * 1024 + 1, HttpStatusCode.RequestEntityTooLarge, "Production")]
    [TestCase(32 * 1024, 16 * 1024, HttpStatusCode.OK, "Production")]
    public async Task ChunkedBodyRespectsServerAndCourseworkLimits(int serverLimit, int bodyLength, HttpStatusCode status,
        string environment)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            EnvironmentName = environment
        });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = serverLimit;
            options.Listen(IPAddress.Loopback, 0);
        });

        await using var app = builder.Build();
        var observedRequest = new TaskCompletionSource<(bool Chunked, long? Length)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpointCalls = 0;
        app.UseRouting();
        app.Use(async (http, next) =>
        {
            observedRequest.TrySetResult((http.Request.Headers.TransferEncoding.ToString() == "chunked",
                http.Request.ContentLength));
            await next(http);
        });
        app.UseMiddleware<AdministrationResponseMiddleware>();
        app.UseMiddleware<AdministrationBodyLimitMiddleware>();
        app.MapPost("/payload", async (HttpRequest request) =>
        {
            Interlocked.Increment(ref endpointCalls);
            using var body = new MemoryStream();
            await request.Body.CopyToAsync(body, request.HttpContext.RequestAborted);
            return Results.Text(body.Length.ToString(CultureInfo.InvariantCulture));
        }).WithMetadata(new AdministrationEndpointMetadata());
        await app.StartAsync(timeout.Token);

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/payload")
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(new byte[bodyLength])
        };
        request.Headers.TransferEncodingChunked = true;
        using var response = await client.SendAsync(request, timeout.Token);

        var framing = await observedRequest.Task.WaitAsync(timeout.Token);
        Assert.That(framing.Chunked, Is.True);
        Assert.That(framing.Length, Is.Null);
        Assert.That(response.StatusCode, Is.EqualTo(status));
        Assert.That(Volatile.Read(ref endpointCalls), Is.EqualTo(status == HttpStatusCode.OK ? 1 : 0));
        if (status == HttpStatusCode.OK)
            Assert.That(await response.Content.ReadAsStringAsync(timeout.Token), Is.EqualTo(bodyLength.ToString(CultureInfo.InvariantCulture)));
    }
}
