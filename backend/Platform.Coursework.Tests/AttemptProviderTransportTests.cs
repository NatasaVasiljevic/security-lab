using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Platform.Api.Modules.Access;
using Platform.Api.Modules.Access.Integration;

namespace Platform.Coursework.Tests;

public sealed class AttemptProviderTransportTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task StalledBodyIsUnavailableAndTransportIsAborted(bool cancelCaller)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var caller = new CancellationTokenSource();
        var headersSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var peerAborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        app.MapGet("/v1/attempts/{id:guid}/metadata", async (HttpContext http) =>
        {
            http.Response.Headers[HttpAttemptStore.ContractHeader] = HttpAttemptStore.Contract;
            using var observe = http.RequestAborted.Register(() => peerAborted.TrySetResult());
            await http.Response.WriteAsync("{");
            await http.Response.Body.FlushAsync();
            headersSent.TrySetResult();
            await Task.WhenAny(peerAborted.Task, Task.Delay(TimeSpan.FromSeconds(15)));
        });
        await app.StartAsync(deadline.Token);
        using var client = new HttpClient(new SocketsHttpHandler { MaxResponseDrainSize = 0 })
        {
            BaseAddress = new Uri(app.Urls.Single() + "/v1/"),
            Timeout = Timeout.InfiniteTimeSpan
        };

        var elapsed = Stopwatch.StartNew();
        var pending = new HttpAttemptStore(client).FindAttemptAsync(Guid.NewGuid(), caller.Token).AsTask();
        await headersSent.Task.WaitAsync(deadline.Token);
        if (cancelCaller) caller.Cancel();
        var result = await pending.WaitAsync(deadline.Token);
        Assert.That(result.Status, Is.EqualTo(PortStatus.Unavailable));
        Assert.That(result.Value, Is.Null);
        Assert.That(elapsed.Elapsed, Is.LessThan(TimeSpan.FromSeconds(12)));
        await peerAborted.Task.WaitAsync(deadline.Token);
    }
}
