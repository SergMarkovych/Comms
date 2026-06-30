using System.Text.Encodings.Web;
using System.Threading.Tasks;
using Comms.App.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Authentication
{
    // The API-key gate is now an AuthenticationHandler (ADR-0008). These tests drive the handler
    // directly with a DefaultHttpContext (the project has no TestServer) and assert the contract:
    // NoResult on a missing header (so Bearer can still evaluate under Mode=Both), Fail on a wrong key,
    // Success on the correct key, and NoResult when the key is unconfigured (fail-closed: the fallback
    // policy then 401s the request, in every environment — AB#472/457).
    [TestClass]
    public class ApiKeyAuthenticationHandlerTests
    {
        private const string ConfiguredKey = "the-configured-api-key";
        private const string ApiKeyHeader = "X-Comms-Api-Key";

        [TestMethod]
        public async Task KeyConfigured_NoHeader_ReturnsNoResult()
        {
            var (handler, _) = await BuildAsync(ConfiguredKey, apiKey: null).ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.None,
                "A configured key with no header must return NoResult so Bearer can still evaluate.");
            Assert.IsFalse(result.Succeeded, "No header must not authenticate.");
        }

        [TestMethod]
        public async Task KeyConfigured_WrongHeader_Fails()
        {
            var (handler, _) = await BuildAsync(ConfiguredKey, apiKey: "not-the-right-key")
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.Failure != null,
                "A configured key with a mismatched header must Fail (a present-but-wrong key is an attack).");
            Assert.IsFalse(result.Succeeded, "A wrong key must not authenticate.");
        }

        [TestMethod]
        public async Task KeyConfigured_CorrectHeader_Succeeds()
        {
            var (handler, _) = await BuildAsync(ConfiguredKey, apiKey: ConfiguredKey).ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.Succeeded, "The correct key must authenticate.");
            Assert.IsTrue(
                result.Principal.HasClaim(c => c.Type == ApiKeyAuthenticationHandler.AuthTypeClaim),
                "A success ticket must carry the auth-type claim.");
        }

        // Fail-closed: an unconfigured key authenticates nobody. The fallback policy then 401s the
        // request (closed-by-default), so an unconfigured control plane never passes private messages.
        [TestMethod]
        public async Task NoKeyConfigured_NoHeader_ReturnsNoResult_FailsClosed()
        {
            var (handler, _) = await BuildAsync(configuredApiKey: string.Empty, apiKey: null)
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.None,
                "An unconfigured key must NOT authenticate; NoResult lets the fallback policy 401.");
            Assert.IsFalse(result.Succeeded, "An unconfigured key must never authenticate (fail-closed).");
        }

        // Even a presented header cannot satisfy an unconfigured key — there is nothing to match against.
        [TestMethod]
        public async Task NoKeyConfigured_WithHeader_ReturnsNoResult_FailsClosed()
        {
            var (handler, _) = await BuildAsync(configuredApiKey: string.Empty, apiKey: "anything")
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsFalse(result.Succeeded, "An unconfigured key must never authenticate, even with a header.");
        }

        // AB#718: the admin key issues the all-channels ("*") claim.
        [TestMethod]
        public async Task AdminKey_Succeeds_WithStarChannelClaim()
        {
            var (handler, _) = await BuildAsync(ConfiguredKey, apiKey: ConfiguredKey).ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.Succeeded, "The admin key must authenticate.");
            Assert.AreEqual(
                ApiKeyAuthenticationHandler.AdminChannel,
                result.Principal.FindFirst(ApiKeyAuthenticationHandler.ChannelClaim)?.Value,
                "The admin key must carry the all-channels '*' claim.");
        }

        // A per-channel key authenticates and carries ITS channel as the claim.
        [TestMethod]
        public async Task ChannelKey_Succeeds_WithItsOwnChannelClaim()
        {
            var (handler, _) = await BuildAsync(
                ConfiguredKey,
                apiKey: "key-for-cha",
                channelKeys: new() { ["cha"] = "key-for-cha", ["chb"] = "key-for-chb" })
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.Succeeded, "A valid per-channel key must authenticate.");
            Assert.AreEqual(
                "cha",
                result.Principal.FindFirst(ApiKeyAuthenticationHandler.ChannelClaim)?.Value,
                "A per-channel key must carry its own channelId as the claim, not '*'.");
        }

        // An unknown key (matching neither admin nor any channel) Fails.
        [TestMethod]
        public async Task UnknownKey_Fails()
        {
            var (handler, _) = await BuildAsync(
                ConfiguredKey,
                apiKey: "totally-unknown-key",
                channelKeys: new() { ["cha"] = "key-for-cha" })
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.Failure != null, "A key matching nothing must Fail.");
            Assert.IsFalse(result.Succeeded, "An unknown key must not authenticate.");
        }

        // Fail-closed only when there is NO valid key at all: an empty admin key but a configured channel
        // key still authenticates that channel's holder (the gate is open for channel keys, not for nobody).
        [TestMethod]
        public async Task EmptyAdminKey_WithChannelKey_StillAuthenticatesChannelKey()
        {
            var (handler, _) = await BuildAsync(
                configuredApiKey: string.Empty,
                apiKey: "key-for-cha",
                channelKeys: new() { ["cha"] = "key-for-cha" })
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.Succeeded,
                "With an empty admin key but a configured channel key, the channel key must still authenticate.");
            Assert.AreEqual(
                "cha",
                result.Principal.FindFirst(ApiKeyAuthenticationHandler.ChannelClaim)?.Value,
                "The channel-key holder must carry its channel claim even when the admin key is empty.");
        }

        private static async Task<(ApiKeyAuthenticationHandler Handler, HttpContext Context)> BuildAsync(
            string configuredApiKey,
            string apiKey,
            Dictionary<string, string> channelKeys = null)
        {
            var options = new ApiKeyAuthenticationSchemeOptions
            {
                ConfiguredApiKey = configuredApiKey,
                ChannelKeys = channelKeys ?? [],
            };

            var monitor = new StaticOptionsMonitor<ApiKeyAuthenticationSchemeOptions>(options);
            var handler = new ApiKeyAuthenticationHandler(
                monitor, NullLoggerFactory.Instance, UrlEncoder.Default);

            var context = new DefaultHttpContext();
            context.Request.Path = "/api/comms/notify";
            if (apiKey != null)
            {
                context.Request.Headers[ApiKeyHeader] = apiKey;
            }

            var scheme = new AuthenticationScheme(
                ApiKeyAuthenticationHandler.SchemeName,
                ApiKeyAuthenticationHandler.SchemeName,
                typeof(ApiKeyAuthenticationHandler));

            await handler.InitializeAsync(scheme, context).ConfigureAwait(false);
            return (handler, context);
        }

        private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
        {
            public T CurrentValue => value;

            public T Get(string name) => value;

            public IDisposable OnChange(Action<T, string> listener) => NullDisposable.Instance;

            private sealed class NullDisposable : IDisposable
            {
                public static readonly NullDisposable Instance = new();

                public void Dispose()
                {
                }
            }
        }
    }
}
