// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;

namespace Bugstack
{
    /// <summary>
    /// One error as it will be sent. A <c>BeforeSend</c> hook receives it and may change
    /// the message or metadata, or return null to drop it.
    /// </summary>
    public sealed class BugstackEvent
    {
        internal BugstackEvent(string exceptionType, string message, string stackTrace, RequestInfo? request, string timestamp)
        {
            ExceptionType = exceptionType;
            Message = message;
            StackTrace = stackTrace;
            Request = request;
            Timestamp = timestamp;
        }

        /// <summary>The exception's type, e.g. <c>System.NullReferenceException</c>.</summary>
        public string ExceptionType { get; }

        public string Message { get; set; }

        /// <summary>The exception as .NET prints it (<c>Exception.ToString()</c>), inner exceptions included.</summary>
        public string StackTrace { get; }

        /// <summary>The request it happened in, or null.</summary>
        public RequestInfo? Request { get; }

        public string Timestamp { get; }

        /// <summary>Extra key/value pairs sent with the event.</summary>
        public IDictionary<string, object?> Metadata { get; } = new Dictionary<string, object?>();
    }
}
