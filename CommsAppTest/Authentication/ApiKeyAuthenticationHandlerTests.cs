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
    // The opt-in API-key gate is now an AuthenticationHandler (ADR-0008). These tests drive the handler
    // directly with a DefaultHttpContext (the project has no TestServer) and assert the migrated contract:
    // NoResult on a missing header (so Bearer can still evaluate under Mode=Both), Fail on a wrong key,
    // Success on the correct key, and dev-open when the key is unconfigured.
    [TestClass]
    public class ApiKeyAuthenticationHandlerTests
    {
        private const string ConfiguredKey = "the-configured-api-key";
        private const string ApiKeyHeader = "X-Comms-Api-Key";

        [TestMethod]
        public async Task KeyConfigured_NoHeader_ReturnsNoResult()
        {
            var (handler, context) = await BuildAsync(ConfiguredKey, devOpen: false, apiKey: null)
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.None,
                "A configured key with no header must return NoResult so Bearer can still evaluate.");
            Assert.IsFalse(result.Succeeded, "No header must not authenticate.");
        }

        [TestMethod]
        public async Task KeyConfigured_WrongHeader_Fails()
        {
            var (handler, _) = await BuildAsync(ConfiguredKey, devOpen: false, apiKey: "not-the-right-key")
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.Failure != null,
                "A configured key with a mismatched header must Fail (a present-but-wrong key is an attack).");
            Assert.IsFalse(result.Succeeded, "A wrong key must not authenticate.");
        }

        [TestMethod]
        public async Task KeyConfigured_CorrectHeader_Succeeds()
        {
            var (handler, _) = await BuildAsync(ConfiguredKey, devOpen: false, apiKey: ConfiguredKey)
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.Succeeded, "The correct key must authenticate.");
            Assert.IsTrue(
                result.Principal.HasClaim(c => c.Type == ApiKeyAuthenticationHandler.AuthTypeClaim),
                "A success ticket must carry the auth-type claim.");
        }

        [TestMethod]
        public async Task NoKeyConfigured_DevOpen_NoHeader_Succeeds_BackCompatRemainsOpen()
        {
            var (handler, _) = await BuildAsync(configuredApiKey: string.Empty, devOpen: true, apiKey: null)
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.Succeeded,
                "With no key configured in non-Production dev, the gate stays open (synthetic dev principal).");
        }

        // The surface-gating intent: the webhook and /health stay reachable. The handler is now a scheme
        // satisfying a fallback policy; those routes carry [AllowAnonymous] (webhook controller / health
        // mapping). When the key is unconfigured but devOpen is OFF (e.g. Production path is unreachable
        // here because it throws at startup), an absent header yields NoResult — the fallback policy then
        // 401s a gated route, which is the intended closed-by-default posture for non-anonymous surfaces.
        [TestMethod]
        public async Task NoKeyConfigured_NotDevOpen_NoHeader_ReturnsNoResult()
        {
            var (handler, _) = await BuildAsync(configuredApiKey: string.Empty, devOpen: false, apiKey: null)
                .ConfigureAwait(false);

            var result = await handler.AuthenticateAsync().ConfigureAwait(false);

            Assert.IsTrue(result.None,
                "Unconfigured + not dev-open must NOT silently authenticate; it yields NoResult.");
            Assert.IsFalse(result.Succeeded, "Unconfigured + not dev-open must not authenticate.");
        }

        private static async Task<(ApiKeyAuthenticationHandler Handler, HttpContext Context)> BuildAsync(
            string configuredApiKey,
            bool devOpen,
            string apiKey)
        {
            var options = new ApiKeyAuthenticationSchemeOptions
            {
                ConfiguredApiKey = configuredApiKey,
                DevOpenWhenUnconfigured = devOpen,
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
