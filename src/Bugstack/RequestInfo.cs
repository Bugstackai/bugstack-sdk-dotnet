// SPDX-License-Identifier: Apache-2.0
namespace Bugstack
{
    /// <summary>
    /// The request an error happened in. <see cref="Route"/> is the route TEMPLATE the
    /// framework matched (<c>/api/orders/{id}</c>), never the URL: Bugstack uses it to
    /// find the code that handled the request, and a URL with ids in it would split
    /// one bug into many.
    /// </summary>
    public sealed class RequestInfo
    {
        public RequestInfo(string? route, string? method, int? statusCode = null)
        {
            Route = route;
            Method = method;
            StatusCode = statusCode;
        }

        public string? Route { get; }

        public string? Method { get; }

        public int? StatusCode { get; }
    }
}
