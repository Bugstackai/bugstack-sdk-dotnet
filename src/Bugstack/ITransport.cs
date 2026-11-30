// SPDX-License-Identifier: Apache-2.0
using System;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace Bugstack
{
    /// <summary>
    /// Sends one JSON payload and answers the HTTP status. The SDK's own posts to the
    /// ingest endpoint; a test can pass its own through <see cref="BugstackOptions.Transport"/>.
    /// </summary>
    public interface ITransport
    {
        Task<int> SendAsync(string json);
    }

    internal sealed class HttpTransport : ITransport
    {
        private readonly HttpClient _http;
        private readonly Uri _endpoint;
        private readonly string _apiKey;

        public HttpTransport(string endpoint, string apiKey, TimeSpan timeout)
        {
            _http = new HttpClient { Timeout = timeout };
            _endpoint = new Uri(endpoint);
            _apiKey = apiKey;
        }

        public async Task<int> SendAsync(string json)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("X-BugStack-API-Key", _apiKey);
            request.Headers.TryAddWithoutValidation("X-BugStack-SDK-Version", SdkVersion.Value);
            request.Headers.TryAddWithoutValidation("User-Agent", "bugstack-dotnet/" + SdkVersion.Value);
            using var response = await _http.SendAsync(request).ConfigureAwait(false);
            return (int)response.StatusCode;
        }
    }

    internal static class SdkVersion
    {
        public static readonly string Value =
            typeof(SdkVersion).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";
    }
}
