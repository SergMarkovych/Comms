using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Comms.App.Authentication
{
    public sealed class ApiKeyAuthenticationHandler(
        IOptionsMonitor<ApiKeyAuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<ApiKeyAuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "ApiKey";
        public const string ApiKeyHeader = "X-Comms-Api-Key";
        public const string AuthTypeClaim = "comms:auth-type";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var configuredKey = Options.ConfiguredApiKey ?? string.Empty;

            if (configuredKey.Length == 0)
            {
                // WHY: a fallback authorization policy 401s an unauthenticated request, which would
                // invert the long-standing "unconfigured key => open for local dev" contract. When the
                // key is unset AND this is a non-Production dev host (the only place that flag is set;
                // Production with an empty key throws at startup), authenticate a synthetic principal so
                // the fallback policy passes. This dev-open path can never reach Production.
                if (Options.DevOpenWhenUnconfigured)
                {
                    return Task.FromResult(AuthenticateResult.Success(BuildTicket("ApiKey-DevOpen")));
                }

                return Task.FromResult(AuthenticateResult.NoResult());
            }

            if (!Request.Headers.TryGetValue(ApiKeyHeader, out var presented))
            {
                // No header => let other registered schemes (e.g. Bearer under Mode=Both) evaluate.
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            return KeyMatches(configuredKey, presented.ToString())
                ? Task.FromResult(AuthenticateResult.Success(BuildTicket("ApiKey")))
                : Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        }

        private AuthenticationTicket BuildTicket(string authType)
        {
            var identity = new ClaimsIdentity(
                [new Claim(AuthTypeClaim, authType)],
                SchemeName);

            return new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
        }

        private static bool KeyMatches(string configuredKey, string presented)
        {
            if (string.IsNullOrEmpty(presented))
            {
                return false;
            }

            var expectedBytes = Encoding.UTF8.GetBytes(configuredKey);
            var presentedBytes = Encoding.UTF8.GetBytes(presented);
            return CryptographicOperations.FixedTimeEquals(expectedBytes, presentedBytes);
        }
    }
}
