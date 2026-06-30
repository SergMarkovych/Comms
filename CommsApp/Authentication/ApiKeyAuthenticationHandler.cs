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

        // Carries the channel scope of the authenticated key. The admin key issues AdminChannel ("*",
        // all channels); a per-channel key issues its own channelId. IChannelAccessAuthorizer reads it.
        public const string ChannelClaim = "comms:channel";
        public const string AdminChannel = "*";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var configuredKey = Options.ConfiguredApiKey ?? string.Empty;
            var channelKeys = Options.ChannelKeys;
            var hasChannelKeys = channelKeys != null && channelKeys.Count > 0;

            if (configuredKey.Length == 0 && !hasChannelKeys)
            {
                // No valid key configured at all => fail closed. NoResult authenticates nobody, so the
                // fallback policy 401s every gated request until an operator sets Comms:ApiKey (or a
                // per-channel key). The control plane carries the owner's private goal/answer/control
                // messages, so an unconfigured gate must never pass them through (AB#472/457). Holds in
                // every environment, dev included.
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            if (!Request.Headers.TryGetValue(ApiKeyHeader, out var presentedValues))
            {
                // No header => let other registered schemes (e.g. Bearer under Mode=Both) evaluate.
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var presented = presentedValues.ToString();

            // Admin key reaches ALL channels and is the only all-channels identity.
            if (configuredKey.Length > 0 && KeyMatches(configuredKey, presented))
            {
                return Task.FromResult(AuthenticateResult.Success(BuildTicket("ApiKey", AdminChannel)));
            }

            // A per-channel key authorizes ONLY its own channel. FixedTimeEquals on every candidate.
            if (hasChannelKeys)
            {
                foreach (var (channelId, channelKey) in channelKeys)
                {
                    if (KeyMatches(channelKey, presented))
                    {
                        return Task.FromResult(
                            AuthenticateResult.Success(BuildTicket("ChannelApiKey", channelId)));
                    }
                }
            }

            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        }

        private AuthenticationTicket BuildTicket(string authType, string channel)
        {
            var identity = new ClaimsIdentity(
                [new Claim(AuthTypeClaim, authType), new Claim(ChannelClaim, channel)],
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
