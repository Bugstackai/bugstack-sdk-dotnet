using System.Collections;
using System.Collections.Concurrent;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Bugstack.Tests;

public sealed class Recording : ITransport
{
    public readonly ConcurrentQueue<string> Sent = new();
    public int[] Statuses = { 202 };
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public Task<int> SendAsync(string json)
    {
        var n = Interlocked.Increment(ref _calls) - 1;
        Sent.Enqueue(json);
        return Task.FromResult(Statuses[Math.Min(n, Statuses.Length - 1)]);
    }
}

public class ClientTests
{
    private static readonly IDictionary NoEnv = new Hashtable();

    private static Client NewClient(BugstackOptions o) => new(o.Resolve(NoEnv));

    private static BugstackOptions Options(ITransport t) => new() { ApiKey = "bsk_test", Transport = t };

    private static Exception Thrown()
    {
        try
        {
            object? o = null;
            _ = o!.ToString();
        }
        catch (Exception e)
        {
            return e;
        }
        throw new InvalidOperationException("unreachable");
    }

    [Fact]
    public void SendsTheErrorInTheIngestShape()
    {
        var t = new Recording();
        var o = Options(t);
        o.Environment = "staging";
        o.Release = "abc123";
        var c = NewClient(o);
        Assert.True(c.Capture(Thrown(), new RequestInfo("/api/orders/{id}", "GET", 500)));
        Assert.True(c.Flush(TimeSpan.FromSeconds(2)));
        var json = Assert.Single(t.Sent);
        Assert.Contains("\"name\":\"System.NullReferenceException\"", json);
        Assert.Contains("\"stackTrace\":\"System.NullReferenceException:", json);
        Assert.Contains("Bugstack.Tests.ClientTests.Thrown()", json);
        Assert.Contains("\"language\":\"csharp\"", json);
        Assert.Contains("\"environment\":\"staging\"", json);
        Assert.Contains("\"request\":{\"route\":\"/api/orders/{id}\",\"method\":\"GET\",\"statusCode\":500}", json);
        Assert.Contains("\"metadata\":{\"release\":\"abc123\"}", json);
        Assert.DoesNotContain("\"file\":", json);
        Assert.DoesNotContain("\"function\":", json);
    }

    [Fact]
    public void DoesNothingWithoutAnApiKey()
    {
        var t = new Recording();
        var c = NewClient(new BugstackOptions { Transport = t });
        Assert.False(c.Capture(Thrown(), null));
        Assert.Equal(0, t.Calls);
    }

    [Fact]
    public void ReadsTheKeyAndSettingsFromTheEnvironment()
    {
        var env = new Hashtable
        {
            ["BUGSTACK_API_KEY"] = "bsk_env",
            ["BUGSTACK_ENDPOINT"] = "http://localhost:9/ingest",
            ["BUGSTACK_ENVIRONMENT"] = "dev",
            ["BUGSTACK_RELEASE"] = "r1",
        };
        var r = new BugstackOptions().Resolve(env);
        Assert.True(r.Enabled);
        Assert.Equal("bsk_env", r.ApiKey);
        Assert.Equal("http://localhost:9/ingest", r.Endpoint);
        Assert.Equal("dev", r.Environment);
        Assert.Equal("r1", r.Release);
    }

    [Fact]
    public void SendsARepeatOnceInsideTheDedupWindow()
    {
        var t = new Recording();
        var c = NewClient(Options(t));
        var e = Thrown();
        Assert.True(c.Capture(e, null));
        Assert.False(c.Capture(e, null));
        c.Flush(TimeSpan.FromSeconds(2));
        Assert.Single(t.Sent);
    }

    [Fact]
    public void BeforeSendCanEditOrDrop()
    {
        var t = new Recording();
        var o = Options(t);
        o.DedupWindow = TimeSpan.Zero;
        o.BeforeSend = ev =>
        {
            if (ev.Message.Contains("drop")) return null;
            ev.Message = "scrubbed";
            ev.Metadata["tenant"] = "t-1";
            return ev;
        };
        var c = NewClient(o);
        Assert.False(c.Capture(new InvalidOperationException("please drop me"), null));
        Assert.True(c.Capture(new InvalidOperationException("card 4111"), null));
        c.Flush(TimeSpan.FromSeconds(2));
        var json = Assert.Single(t.Sent);
        Assert.Contains("\"message\":\"scrubbed\"", json);
        Assert.Contains("\"tenant\":\"t-1\"", json);
    }

    [Fact]
    public void RetriesAServerErrorAndGivesUpOnARefusal()
    {
        var retry = new Recording { Statuses = new[] { 503, 202 } };
        var c = NewClient(Options(retry));
        c.Capture(Thrown(), null);
        Assert.True(c.Flush(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, retry.Calls);

        var refused = new Recording { Statuses = new[] { 401 } };
        var r = NewClient(Options(refused));
        r.Capture(Thrown(), null);
        Assert.True(r.Flush(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, refused.Calls);
    }

    [Fact]
    public void NeverThrowsIntoTheApplication()
    {
        var broken = new Broken();
        var c = NewClient(Options(broken));
        Assert.True(c.Capture(Thrown(), null));
        Assert.True(c.Flush(TimeSpan.FromSeconds(10)));
        var o = Options(new Recording());
        o.BeforeSend = _ => throw new InvalidOperationException("hook bug");
        Assert.False(NewClient(o).Capture(Thrown(), null));
    }

    [Fact]
    public void CapsTheMessage()
    {
        var t = new Recording();
        var c = NewClient(Options(t));
        c.Capture(new Exception(new string('x', 20_000)), null);
        c.Flush(TimeSpan.FromSeconds(2));
        var json = Assert.Single(t.Sent);
        var start = json.IndexOf("\"message\":\"", StringComparison.Ordinal) + 11;
        var end = json.IndexOf('"', start);
        Assert.Equal(Client.MaxMessage, end - start);
    }

    [Fact]
    public void EscapesWhatJsonRequires()
    {
        Assert.Equal("\"a\\\"b\\\\c\\n\\td\\u0001\"", Json.Write("a\"b\\c\n\td\u0001"));
        Assert.Equal("{\"n\":3,\"ok\":true,\"none\":null}", Json.Write(new Dictionary<string, object?> { ["n"] = 3, ["ok"] = true, ["none"] = null }));
    }

    private sealed class Broken : ITransport
    {
        public Task<int> SendAsync(string json) => throw new HttpRequestException("connection refused");
    }
}
