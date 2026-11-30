// SPDX-License-Identifier: Apache-2.0
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bugstack.AspNetCore;

public static class BugstackAspNetCoreExtensions
{
    /// <summary>
    /// Start the SDK from the <c>Bugstack</c> configuration section (ApiKey, Endpoint,
    /// Environment, Release, Enabled, Debug, CaptureUnhandled), falling back to the
    /// <c>BUGSTACK_*</c> environment variables, and watch every request's final status.
    /// Queued errors are sent when the app stops.
    /// </summary>
    public static IServiceCollection AddBugstack(this IServiceCollection services, Action<BugstackOptions>? configure = null)
    {
        services.AddSingleton(sp =>
        {
            var options = new BugstackOptions
            {
                Framework = "aspnetcore",
                FrameworkVersion = typeof(WebApplication).Assembly.GetName().Version?.ToString(3) ?? "",
            };
            sp.GetService<IConfiguration>()?.GetSection("Bugstack").Bind(options);
            configure?.Invoke(options);
            options.Transport ??= sp.GetService<ITransport>();
            return options;
        });
        services.AddHostedService<BugstackLifetime>();
        // First in the pipeline, before anything the app adds: it sees each request's
        // FINAL status, after the app's own error handling has answered it.
        services.AddSingleton<IStartupFilter, BugstackStartupFilter>();
        return services;
    }

    /// <summary>
    /// Note which exception a request raised, and the route that matched. Add it after
    /// your own error-handling middleware and before your endpoints. The request is
    /// reported only if it still ends in a 5xx, so an exception your handler answers with
    /// a 4xx is never reported.
    /// </summary>
    public static IApplicationBuilder UseBugstack(this IApplicationBuilder app)
    {
        BugstackLifetime.EnsureStarted(app.ApplicationServices);
        return app.UseMiddleware<BugstackRecorder>();
    }
}

internal static class Keys
{
    public const string Outer = "Bugstack.Outer";
    public const string Exception = "Bugstack.Exception";
    public const string Route = "Bugstack.Route";
}

internal sealed class BugstackStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        BugstackLifetime.EnsureStarted(app.ApplicationServices);
        app.UseMiddleware<BugstackReporter>();
        next(app);
    };
}

/// <summary>Starts the SDK once, and sends what is queued when the host stops.</summary>
internal sealed class BugstackLifetime : IHostedService
{
    private static readonly object Gate = new();
    private static bool _started;
    private static BugstackOptions? _current;
    private readonly IServiceProvider _services;

    public BugstackLifetime(IServiceProvider services) => _services = services;

    /// <summary>Starts the SDK with this host's options; a second host in the process replaces the first's.</summary>
    public static void EnsureStarted(IServiceProvider services)
    {
        lock (Gate)
        {
            var options = services.GetService<BugstackOptions>();
            if (options == null) return; // AddBugstack was not called: nothing to start.
            if (_started && ReferenceEquals(options, _current)) return;
            BugstackSdk.Init(options);
            _current = options;
            _started = true;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        EnsureStarted(_services);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (Gate)
        {
            if (_started) BugstackSdk.Close();
            _started = false;
            _current = null;
        }
        return Task.CompletedTask;
    }
}

/// <summary>
/// Inside the app's error handling (<c>UseBugstack</c>): notes the exception and the
/// matched route as the exception passes, and lets it go on unchanged. Without the
/// outer reporter (no <c>AddBugstack</c>) it reports on its own.
/// </summary>
internal sealed class BugstackRecorder
{
    private readonly RequestDelegate _next;

    public BugstackRecorder(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex) when (Note(context, ex))
        {
            throw; // never reached: Note answers false, so the exception keeps its stack
        }
    }

    private static bool Note(HttpContext context, Exception ex)
    {
        try
        {
            context.Items[Keys.Exception] = ex;
            context.Items[Keys.Route] = Reporting.RouteOf(context);
            if (!context.Items.ContainsKey(Keys.Outer)) Reporting.Report(context, ex, StatusCodes.Status500InternalServerError);
        }
        catch
        {
            // Reporting must never change the response.
        }
        return false;
    }
}

/// <summary>
/// First in the pipeline (installed by <c>AddBugstack</c>): after everything else has
/// answered, reports a request that ended in a 5xx with the exception it raised.
/// </summary>
internal sealed class BugstackReporter
{
    private readonly RequestDelegate _next;

    public BugstackReporter(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        context.Items[Keys.Outer] = true;
        try
        {
            await _next(context);
        }
        catch (Exception ex) when (Escaped(context, ex))
        {
            throw; // never reached
        }
        if (context.Response.StatusCode < 500) return;
        var error = context.Items[Keys.Exception] as Exception
            ?? context.Features.Get<IExceptionHandlerFeature>()?.Error;
        if (error != null) Reporting.Report(context, error, context.Response.StatusCode);
    }

    /// <summary>An exception nothing handled: the server answers it with a 500.</summary>
    private static bool Escaped(HttpContext context, Exception ex)
    {
        Reporting.Report(context, ex, StatusCodes.Status500InternalServerError);
        return false;
    }
}

internal static class Reporting
{
    private const string Reported = "Bugstack.Reported";

    public static string? RouteOf(HttpContext context)
    {
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        return route != null && !route.StartsWith('/') ? "/" + route : route;
    }

    /// <summary>Reports once per request. Never throws.</summary>
    public static void Report(HttpContext context, Exception ex, int status)
    {
        try
        {
            if (ex is BadHttpRequestException) return;
            if (ex is OperationCanceledException && context.RequestAborted.IsCancellationRequested) return;
            if (context.Items.ContainsKey(Reported)) return;
            context.Items[Reported] = true;
            var route = context.Items[Keys.Route] as string ?? RouteOf(context);
            BugstackSdk.CaptureException(ex, new RequestInfo(route, context.Request.Method, status));
        }
        catch
        {
            // Reporting must never change the response.
        }
    }
}
