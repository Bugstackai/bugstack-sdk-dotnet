// SPDX-License-Identifier: Apache-2.0
using System;

namespace Bugstack
{
    /// <summary>
    /// The SDK's entry point.
    /// <code>
    /// BugstackSdk.Init(new BugstackOptions { ApiKey = "bsk_..." });
    /// try { Risky(); }
    /// catch (Exception e) { BugstackSdk.CaptureException(e); throw; }
    /// </code>
    /// Exceptions nothing catches are reported on their own once initialized. Every
    /// method is safe to call before <c>Init</c> or without an API key: it does
    /// nothing.
    /// </summary>
    public static class BugstackSdk
    {
        private static readonly object Gate = new object();
        private static volatile Client? _client;
        private static bool _unhandledHooked;

        /// <summary>Start reporting. Calling it again replaces the earlier settings.</summary>
        public static void Init(BugstackOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            lock (Gate)
            {
                var previous = _client;
                var resolved = options.Resolve();
                _client = new Client(resolved);
                previous?.Close(TimeSpan.FromSeconds(1));
                if (resolved.Enabled && options.CaptureUnhandled && !_unhandledHooked)
                {
                    AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
                    _unhandledHooked = true;
                }
            }
        }

        /// <summary>Start reporting with an API key and every other setting at its default.</summary>
        public static void Init(string apiKey) => Init(new BugstackOptions { ApiKey = apiKey });

        /// <summary>Report an error. True when it was queued to send.</summary>
        public static bool CaptureException(Exception error) => CaptureException(error, null);

        /// <summary>Report an error that happened while handling a request.</summary>
        public static bool CaptureException(Exception error, RequestInfo? request) =>
            _client is { } c && c.Capture(error, request);

        /// <summary>Wait up to <paramref name="timeout"/> for queued errors to send. True when nothing is left.</summary>
        public static bool Flush(TimeSpan timeout) => _client is not { } c || c.Flush(timeout);

        /// <summary>Send what is queued (up to two seconds) and stop.</summary>
        public static void Close()
        {
            Client? c;
            lock (Gate)
            {
                c = _client;
                _client = null;
            }
            c?.Close(TimeSpan.FromSeconds(2));
        }

        public static bool IsEnabled => _client is { } c && c.Options.Enabled;

        private static void OnUnhandled(object sender, UnhandledExceptionEventArgs e)
        {
            try
            {
                if (_client is { } c && c.Options.Source.CaptureUnhandled && e.ExceptionObject is Exception ex && c.Capture(ex, null))
                {
                    c.Flush(TimeSpan.FromSeconds(2));
                }
            }
            catch
            {
                // Reporting must never change how the process ends.
            }
        }
    }
}
