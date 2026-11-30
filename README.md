# Bugstack .NET SDK

Reports your .NET application's errors to [Bugstack](https://bugstack.ai),
which finds the cause in your repository and opens a pull request with the fix.

- `Bugstack`: the core. No dependencies; .NET Standard 2.0 and .NET 8.
- `Bugstack.AspNetCore`: two lines in an ASP.NET Core app. Every request that
  ends in a 5xx is reported with the route template that matched
  (`/api/orders/{id}`), which Bugstack uses to find the code that handled it.

## ASP.NET Core

```sh
dotnet add package Bugstack.AspNetCore
```

```csharp
using Bugstack.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddBugstack();

var app = builder.Build();
app.UseMiddleware<MyErrorHandling>();   // your own error handling, if any
app.UseBugstack();                       // after it, before your endpoints
app.MapGet("/api/orders/{id}", ...);
app.Run();
```

Set the key in configuration or the environment:

```json
{ "Bugstack": { "ApiKey": "bsk_..." } }
```

What it reports: a request that ends in a 5xx after it raised an exception,
whether the exception escaped or your own handler (or `UseExceptionHandler`)
answered it with a 5xx. What it does not report: an exception your handler
answers with a 4xx, or a request no route matched.

| Setting (`Bugstack:` section) | Default | |
|---|---|---|
| `ApiKey` | `BUGSTACK_API_KEY` | Without a key nothing is sent and the app runs as before. |
| `Environment` | `BUGSTACK_ENVIRONMENT`, else `production` | |
| `Release` | `BUGSTACK_RELEASE` | The deployed version, e.g. a git SHA. |
| `Endpoint` | `BUGSTACK_ENDPOINT`, else Bugstack's | |
| `Enabled` | `true` | |
| `CaptureUnhandled` | `true` | Also report exceptions nothing caught. |
| `Debug` | `false` | Log what is sent, and why anything is dropped, to stderr. |

`AddBugstack(o => o.BeforeSend = ...)` sets anything in code.

## Any .NET application

```sh
dotnet add package Bugstack
```

```csharp
using Bugstack;

BugstackSdk.Init(new BugstackOptions
{
    ApiKey = Environment.GetEnvironmentVariable("BUGSTACK_API_KEY"),
    Release = Environment.GetEnvironmentVariable("GIT_SHA"),
});

try
{
    Handle(request);
}
catch (Exception e)
{
    // The route TEMPLATE, never the URL: one bug, not one per id.
    BugstackSdk.CaptureException(e, new RequestInfo("/api/orders/{id}", "GET"));
    throw;
}
```

Exceptions nothing catches are reported on their own once initialized.
`BugstackSdk.Flush(timeout)` waits for queued errors to send;
`BugstackSdk.Close()` sends what is left and stops.

Change or drop an event before it is sent:

```csharp
new BugstackOptions { BeforeSend = e => e.Message.Contains("card") ? null : e };
```

## How it sends

One background thread POSTs each error (the message, the exception's type,
`Exception.ToString()` with its stack and inner exceptions, and the route,
method and status) to Bugstack with your key in the `X-BugStack-API-Key`
header. A 5xx, a 429 or a network error is retried twice; a 4xx is not. The
same error (type and throwing frame) is sent once a minute. At most 100 errors
wait to send; past that new ones are dropped rather than held. Nothing it does
throws into your application.

## License

Apache-2.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE).
