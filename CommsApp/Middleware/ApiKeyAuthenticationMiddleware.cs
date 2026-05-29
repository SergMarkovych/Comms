using System.Security.Cryptography;
using System.Text;

namespace Comms.App.Middleware
{
    // Opt-in API-key gate for the api/comms/* surface. When Comms:ApiKey is empty/unset the gate is
    // OFF (local dev and existing callers are unaffected); when it is configured, every request that
    // reaches this middleware must present a matching X-Comms-Api-Key header or it is rejected with 401
    // before the action runs.
    //
    // This is intentionally a plain shared-secret check, NOT an identity scheme. The Telegram webhook
    // carries its own X-Telegram-Bot-Api-Secret-Token (Telegram cannot present an app key) and /health
    // must stay open, so this middleware is mounted ONLY over the /api/comms path (see Startup.Configure);
    // it never sees the webhook or health requests.
    //
    // SEAM: the production upgrade is Entra ID / JWT bearer auth on this same surface. Replace this
    // UseWhen branch with services.AddAuthentication(...).AddJwtBearer(...) + [Authorize]; the controller,
    // client header plumbing, and exemptions stay the same shape.
    public sealed class ApiKeyAuthenticationMiddleware(RequestDelegate next, string configuredApiKey)
    {
        public const string ApiKeyHeader = "X-Comms-Api-Key";

        // Hold the expected key as bytes so the comparison is allocation-light and constant-time.
        // Empty key => gate disabled (the value is treated as a secret and is never logged).
        private readonly byte[] _expectedKeyBytes = string.IsNullOrEmpty(configuredApiKey)
            ? []
            : Encoding.UTF8.GetBytes(configuredApiKey);

        public async Task InvokeAsync(HttpContext context)
        {
            if (_expectedKeyBytes.Length == 0)
            {
                // Auth not configured: opt-in is off, pass everything through.
                await next(context).ConfigureAwait(false);
                return;
            }

            if (!context.Request.Headers.TryGetValue(ApiKeyHeader, out var presented)
                || !KeyMatches(presented.ToString()))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            await next(context).ConfigureAwait(false);
        }

        private bool KeyMatches(string presented)
        {
            if (string.IsNullOrEmpty(presented))
            {
                return false;
            }

            var presentedBytes = Encoding.UTF8.GetBytes(presented);
            return CryptographicOperations.FixedTimeEquals(_expectedKeyBytes, presentedBytes);
        }
    }
}
