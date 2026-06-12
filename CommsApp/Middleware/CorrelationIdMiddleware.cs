using Microsoft.AspNetCore.Http;

namespace Comms.App.Middleware
{
    public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
    {
        private const string HeaderName = "X-Correlation-ID";
        private const int MaxLength = 128;

        public async Task Invoke(HttpContext context)
        {
            if (context.Request.Headers.TryGetValue(HeaderName, out var supplied)
                && TrySanitize(supplied.ToString(), out var correlationId))
            {
                context.TraceIdentifier = correlationId;
            }

            var traceId = context.TraceIdentifier;

            // Response headers cannot be set after the response has started, so register the echo on the
            // OnStarting callback, which fires just before the first byte is flushed.
            context.Response.OnStarting(() =>
            {
                context.Response.Headers[HeaderName] = traceId;
                return Task.CompletedTask;
            });

            using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = traceId }))
            {
                await next(context);
            }
        }

        // A client-supplied correlation id flows into logs and a response header, so allow only printable
        // ASCII (0x20-0x7E) and reject over-long values; an invalid value is ignored and the framework-
        // generated TraceIdentifier is kept. The allow-list closes the whole non-ASCII log-forging class:
        // CR/LF header-injection plus Unicode line/paragraph separators (U+2028/U+2029) and zero-width/
        // format chars (U+200B etc.) that some log viewers render as line breaks. A real correlation id
        // (GUID, hex, W3C trace-id, alphanumeric + hyphens) is always ASCII, so this is more than enough.
        private static bool TrySanitize(string value, out string sanitized)
        {
            sanitized = string.Empty;

            if (string.IsNullOrWhiteSpace(value) || value.Length > MaxLength)
            {
                return false;
            }

            foreach (var c in value)
            {
                if (c < ' ' || c > '~')
                {
                    return false;
                }
            }

            sanitized = value;
            return true;
        }
    }
}
