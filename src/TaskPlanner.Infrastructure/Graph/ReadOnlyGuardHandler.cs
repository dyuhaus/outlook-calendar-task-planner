using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TaskPlanner.Core.Graph;
using TaskPlanner.Infrastructure.Logging;

namespace TaskPlanner.Infrastructure.Graph
{
    public sealed class WriteBlockedException : InvalidOperationException
    {
        public WriteBlockedException(string message)
            : base(message)
        {
        }
    }

    /// <summary>Thrown by an <see cref="AccessTokenProvider"/> when the user must sign in again.</summary>
    public sealed class AuthenticationRequiredException : Exception
    {
        public AuthenticationRequiredException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// v0.1 (M0) and v0.2 (M1) write nothing: every HTTP method other than GET is refused before it leaves the process.
    /// This is a structural guarantee that M0 makes no calendar writes of any kind.
    /// </summary>
    public sealed class ReadOnlyGuardHandler : DelegatingHandler
    {
        private static int _blocked;
        private readonly ILog _log;

        /// <summary>Write requests refused in this process. Shown on the About screen; expected to stay 0.</summary>
        public static int BlockedCount => System.Threading.Volatile.Read(ref _blocked);

        /// <summary>Also counts the writer guard's refusals (SPEC 0.11), so About shows one number.</summary>
        internal static void CountBlocked() => System.Threading.Interlocked.Increment(ref _blocked);

        public ReadOnlyGuardHandler(HttpMessageHandler inner, ILog log)
            : base(inner)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get)
            {
                System.Threading.Interlocked.Increment(ref _blocked);
                _log.Warn("Safety", "safety.refused",
                    LogField.Of("rule", "M0-read-only"),
                    LogField.Of("method", request.Method.Method),
                    LogField.Of("endpoint", GraphRequests.EndpointPattern(request.RequestUri?.AbsoluteUri ?? string.Empty)));
                throw new WriteBlockedException("Task Planner writes nothing in this version: " + request.Method.Method + " requests are never sent.");
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}
