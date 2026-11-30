// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections;
using System.Collections.Generic;

namespace Bugstack
{
    /// <summary>
    /// How the SDK reports. Every setting has a default, and the API key, endpoint,
    /// environment and release are read from <c>BUGSTACK_API_KEY</c>,
    /// <c>BUGSTACK_ENDPOINT</c>, <c>BUGSTACK_ENVIRONMENT</c> and <c>BUGSTACK_RELEASE</c>
    /// when not set here.
    /// </summary>
    public sealed class BugstackOptions
    {
        public const string DefaultEndpoint = "https://dashboard.bugstack.ai/api/ingest/sdk";

        /// <summary>The project's API key from the Bugstack dashboard. Without one the SDK does nothing.</summary>
        public string? ApiKey { get; set; }

        public string? Endpoint { get; set; }

        public string? Environment { get; set; }

        /// <summary>The deployed version, e.g. a git SHA.</summary>
        public string? Release { get; set; }

        public bool Enabled { get; set; } = true;

        /// <summary>Log what the SDK sends, and why it drops anything, to stderr.</summary>
        public bool Debug { get; set; }

        /// <summary>Report exceptions nothing caught (AppDomain.UnhandledException). On by default.</summary>
        public bool CaptureUnhandled { get; set; } = true;

        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>Events waiting to send; past this, new events are dropped rather than held.</summary>
        public int MaxQueue { get; set; } = 100;

        /// <summary>The same error (type and throwing frame) is sent once per window.</summary>
        public TimeSpan DedupWindow { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>Change an event before it is sent, or return null to drop it.</summary>
        public Func<BugstackEvent, BugstackEvent?>? BeforeSend { get; set; }

        /// <summary>Replace the HTTP transport, for tests.</summary>
        public ITransport? Transport { get; set; }

        /// <summary>Set by an integration (e.g. Bugstack.AspNetCore); applications rarely need it.</summary>
        public string Framework { get; set; } = "";

        public string FrameworkVersion { get; set; } = "";

        internal ResolvedOptions Resolve() => Resolve(Env.Process);

        internal ResolvedOptions Resolve(IDictionary env)
        {
            string? Get(string name) => env[name] is string s && s.Trim().Length > 0 ? s.Trim() : null;
            string? NonEmpty(string? v) => v is { } s && s.Trim().Length > 0 ? s.Trim() : null;
            var apiKey = NonEmpty(ApiKey) ?? Get("BUGSTACK_API_KEY");
            return new ResolvedOptions(
                apiKey,
                NonEmpty(Endpoint) ?? Get("BUGSTACK_ENDPOINT") ?? DefaultEndpoint,
                NonEmpty(Environment) ?? Get("BUGSTACK_ENVIRONMENT") ?? "production",
                NonEmpty(Release) ?? Get("BUGSTACK_RELEASE"),
                Enabled && apiKey != null,
                this);
        }
    }

    internal sealed class ResolvedOptions
    {
        public ResolvedOptions(string? apiKey, string endpoint, string environment, string? release, bool enabled, BugstackOptions source)
        {
            ApiKey = apiKey;
            Endpoint = endpoint;
            Environment = environment;
            Release = release;
            Enabled = enabled;
            Source = source;
        }

        public string? ApiKey { get; }
        public string Endpoint { get; }
        public string Environment { get; }
        public string? Release { get; }
        public bool Enabled { get; }
        public BugstackOptions Source { get; }
    }

    internal static class Env
    {
        public static IDictionary Process => System.Environment.GetEnvironmentVariables();
    }
}
