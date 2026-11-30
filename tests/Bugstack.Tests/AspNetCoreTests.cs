using System.Net;
using Bugstack.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Bugstack.Tests;

public class AspNetCoreTests : IAsyncLifetime
{
    private readonly Recording _sent = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Bugstack:ApiKey"] = "bsk_test";
        builder.Configuration["Bugstack:Environment"] = "test";
        builder.Configuration["Bugstack:Release"] = "r42";
        builder.Configuration["Bugstack:CaptureUnhandled"] = "false";
        builder.Services.AddSingleton<ITransport>(_sent);
        builder.Services.AddBugstack();
        _app = builder.Build();

        // The app's own error handling, outside UseBugstack, as the README says.
        _app.Use(async (ctx, next) =>
        {
            try
            {
                await next();
            }
            catch (KeyNotFoundException)
            {
                ctx.Response.StatusCode = 404;
            }
            catch (Exception)
            {
                ctx.Response.StatusCode = 500;
            }
        });
        _app.UseBugstack();

        _app.MapGet("/api/orders/{id}/total", (string id) =>
        {
            object? order = null;
            return order!.ToString() + id;
        });
        _app.MapGet("/api/orders/{id}/missing", string (string id) => throw new KeyNotFoundException("no order " + id));
        _app.MapGet("/api/orders/{id}/rejected", (string id) => Results.BadRequest("bad id " + id));
        await _app.StartAsync();
        _http = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task ReportsAFailedRequestWithTheRouteTemplate()
    {
        var res = await _http.GetAsync("/api/orders/A-17/total");
        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.True(BugstackSdk.Flush(TimeSpan.FromSeconds(5)));
        var json = Assert.Single(_sent.Sent);
        Assert.Contains("\"name\":\"System.NullReferenceException\"", json);
        Assert.Contains("\"route\":\"/api/orders/{id}/total\"", json);
        Assert.Contains("\"method\":\"GET\"", json);
        Assert.Contains("\"statusCode\":500", json);
        Assert.Contains("\"framework\":\"aspnetcore\"", json);
        Assert.Contains("\"environment\":\"test\"", json);
        Assert.Contains("\"release\":\"r42\"", json);
        Assert.Contains("AspNetCoreTests", json);
        Assert.DoesNotContain("A-17", json);
    }

    [Fact]
    public async Task DoesNotReportWhatTheAppAnsweredWithA4xx()
    {
        // An exception the app's own handler maps to a 404 is not a bug report.
        var missing = await _http.GetAsync("/api/orders/7/missing");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        var rejected = await _http.GetAsync("/api/orders/7/rejected");
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var unknown = await _http.GetAsync("/no/such/route");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.True(BugstackSdk.Flush(TimeSpan.FromSeconds(5)));
        Assert.Empty(_sent.Sent);
    }
}

public class NoKeyTests
{
    [Fact]
    public async Task AnAppWithoutAKeyRunsAsBeforeAndSendsNothing()
    {
        if (Environment.GetEnvironmentVariable("BUGSTACK_API_KEY") != null) return;
        var sent = new Recording();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<ITransport>(sent);
        builder.Services.AddBugstack();
        await using var app = builder.Build();
        app.UseBugstack();
        app.MapGet("/boom", () => { throw new InvalidOperationException("boom"); });
        await app.StartAsync();
        try
        {
            // TestServer hands an unhandled exception back to the caller.
            await Assert.ThrowsAsync<InvalidOperationException>(() => app.GetTestClient().GetAsync("/boom"));
            Assert.False(BugstackSdk.IsEnabled);
            Assert.True(BugstackSdk.Flush(TimeSpan.FromSeconds(1)));
            Assert.Empty(sent.Sent);
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
