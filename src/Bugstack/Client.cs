// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Bugstack
{
    /// <summary>
    /// Builds events and sends them from one background thread. Never throws into the
    /// application: every failure is dropped (and logged when Debug is on).
    /// </summary>
    internal sealed class Client
    {
        internal const int MaxStack = 128_000;
        internal const int MaxMessage = 16_000;
        private const int MaxAttempts = 3;

        private readonly ResolvedOptions _options;
        private readonly ITransport _transport;
        private readonly BlockingCollection<string> _queue;
        private readonly ConcurrentDictionary<string, long> _lastSent = new ConcurrentDictionary<string, long>();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private int _pending;

        public Client(ResolvedOptions options)
        {
            _options = options;
            var src = options.Source;
            _transport = src.Transport ?? new HttpTransport(options.Endpoint, options.ApiKey ?? "", src.Timeout);
            _queue = new BlockingCollection<string>(Math.Max(1, src.MaxQueue));
            if (options.Enabled)
            {
                var worker = new Thread(Run) { IsBackground = true, Name = "bugstack-transport" };
                worker.Start();
            }
        }

        public ResolvedOptions Options => _options;

        /// <summary>Queue one error. True when queued; false when disabled, dropped or deduplicated.</summary>
        public bool Capture(Exception? error, RequestInfo? request)
        {
            if (!_options.Enabled || _stop.IsCancellationRequested || error == null) return false;
            try
            {
                var src = _options.Source;
                var type = error.GetType().FullName ?? error.GetType().Name;
                var key = DedupKey(error);
                var now = Stopwatch.GetTimestamp();
                var window = (long)(src.DedupWindow.TotalSeconds * Stopwatch.Frequency);
                if (_lastSent.TryGetValue(key, out var previous) && now - previous < window)
                {
                    Log($"dropped a repeat of {type} inside the dedup window");
                    return false;
                }
                var message = string.IsNullOrEmpty(error.Message) ? type : error.Message;
                BugstackEvent? ev = new BugstackEvent(
                    type,
                    Cap(message, MaxMessage),
                    Cap(error.ToString(), MaxStack),
                    request,
                    DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
                if (_options.Release != null) ev.Metadata["release"] = _options.Release;
                if (src.BeforeSend != null)
                {
                    ev = src.BeforeSend(ev);
                    if (ev == null)
                    {
                        Log($"BeforeSend dropped {type}");
                        return false;
                    }
                }
                var json = Json.Write(Payload(ev));
                Interlocked.Increment(ref _pending);
                if (!_queue.TryAdd(json))
                {
                    Interlocked.Decrement(ref _pending);
                    Log($"queue full ({src.MaxQueue}); dropped {type}");
                    return false;
                }
                _lastSent[key] = now;
                if (_lastSent.Count > 1_000) _lastSent.Clear();
                return true;
            }
            catch (Exception e)
            {
                Log($"could not capture: {e.GetType().Name}: {e.Message}");
                return false;
            }
        }

        /// <summary>Wait until every queued event was sent or given up on, at most <paramref name="timeout"/>.</summary>
        public bool Flush(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (Volatile.Read(ref _pending) > 0)
            {
                if (DateTime.UtcNow >= deadline) return false;
                Thread.Sleep(10);
            }
            return true;
        }

        public void Close(TimeSpan timeout)
        {
            Flush(timeout);
            _stop.Cancel();
        }

        internal IDictionary<string, object?> Payload(BugstackEvent ev)
        {
            var err = new Dictionary<string, object?>
            {
                ["message"] = ev.Message,
                ["name"] = ev.ExceptionType,
                ["errorType"] = ev.ExceptionType,
                // No `file` / `function`: ingest turns them into one line-less frame that
                // then stands in for the whole stack. The text names every frame.
                ["stackTrace"] = ev.StackTrace,
            };
            var src = _options.Source;
            var env = new Dictionary<string, object?>
            {
                ["language"] = "csharp",
                ["languageVersion"] = RuntimeInformation.FrameworkDescription,
                ["framework"] = src.Framework,
                ["frameworkVersion"] = src.FrameworkVersion,
                ["os"] = RuntimeInformation.OSDescription,
                ["sdkVersion"] = SdkVersion.Value,
                ["environment"] = _options.Environment,
            };
            var body = new Dictionary<string, object?>
            {
                ["apiKey"] = _options.ApiKey,
                ["error"] = err,
                ["environment"] = env,
                ["timestamp"] = ev.Timestamp,
            };
            if (ev.Request is { } r)
            {
                var req = new Dictionary<string, object?>();
                if (r.Route != null) req["route"] = r.Route;
                if (r.Method != null) req["method"] = r.Method;
                if (r.StatusCode != null) req["statusCode"] = r.StatusCode.Value;
                body["request"] = req;
            }
            if (ev.Metadata.Count > 0) body["metadata"] = new Dictionary<string, object?>(ev.Metadata);
            return body;
        }

        private void Run()
        {
            try
            {
                foreach (var json in _queue.GetConsumingEnumerable(_stop.Token))
                {
                    try
                    {
                        Send(json);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _pending);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // closed
            }
        }

        private void Send(string json)
        {
            var backoff = 500;
            for (var attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                try
                {
                    var status = _transport.SendAsync(json).GetAwaiter().GetResult();
                    if (status >= 200 && status < 300)
                    {
                        Log($"sent ({status})");
                        return;
                    }
                    if (status != 429 && status < 500)
                    {
                        // A 4xx is the server refusing this event (a bad key, a bad payload): retrying cannot help.
                        Log($"refused ({status}); not retried");
                        return;
                    }
                    Log($"attempt {attempt} answered {status}");
                }
                catch (Exception e)
                {
                    Log($"attempt {attempt} failed: {e.GetType().Name}: {e.Message}");
                }
                if (attempt < MaxAttempts)
                {
                    if (_stop.Token.WaitHandle.WaitOne(backoff)) return;
                    backoff *= 2;
                }
            }
        }

        private static string DedupKey(Exception error)
        {
            var top = new StackTrace(error, false).GetFrame(0)?.GetMethod();
            return error.GetType().FullName + "|" + (top == null ? "" : top.DeclaringType?.FullName + "." + top.Name);
        }

        private static string Cap(string s, int max) => s.Length <= max ? s : s.Substring(0, max);

        private void Log(string message)
        {
            if (_options.Source.Debug) Console.Error.WriteLine("[bugstack] " + message);
        }
    }
}
