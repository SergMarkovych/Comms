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
                // Unconfigured key => fail closed. NoResult authenticates nobody, so the fallback policy
                // 401s every gated request until an operator sets Comms:ApiKey. The control plane carries
                // the owner's private goal/answer/control messages, so an unconfigured gate must never
                // pass them through (AB#472/457). Holds in every environment, dev included.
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
