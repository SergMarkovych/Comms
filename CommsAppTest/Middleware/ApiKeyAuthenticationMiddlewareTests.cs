using System.Threading.Tasks;
using Comms.App.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Middleware
{
    // The opt-in API-key gate is mounted over /api/comms in Startup.Configure. These tests drive the
    // middleware directly with a DefaultHttpContext (the project's controller/HTTP tests instantiate the
    // unit under test rather than spinning a TestServer) and assert the 401-before-next contract.
    [TestClass]
    public class ApiKeyAuthenticationMiddlewareTests
    {
        private const string ConfiguredKey = "the-configured-api-key";
        private const string ApiKeyHeader = "X-Comms-Api-Key";

        [TestMethod]
        public async Task KeyConfigured_NoHeader_Returns401_AndDoesNotCallNext()
        {
            var nextCalled = false;
            var middleware = new ApiKeyAuthenticationMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, ConfiguredKey);
            var context = NewContext("/api/comms/notify", apiKey: null);

            await middleware.InvokeAsync(context).ConfigureAwait(false);

            Assert.AreEqual(StatusCodes.Status401Unauthorized, context.Response.StatusCode,
                "A configured key with no header must be rejected with 401.");
            Assert.IsFalse(nextCalled, "A missing key must short-circuit before the action runs.");
        }

        [TestMethod]
        public async Task KeyConfigured_WrongHeader_Returns401_AndDoesNotCallNext()
        {
            var nextCalled = false;
            var middleware = new ApiKeyAuthenticationMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, ConfiguredKey);
            var context = NewContext("/api/comms/notify", apiKey: "not-the-right-key");

            await middleware.InvokeAsync(context).ConfigureAwait(false);

            Assert.AreEqual(StatusCodes.Status401Unauthorized, context.Response.StatusCode,
                "A configured key with a mismatched header must be rejected with 401.");
            Assert.IsFalse(nextCalled, "A wrong key must short-circuit before the action runs.");
        }

        [TestMethod]
        public async Task KeyConfigured_CorrectHeader_CallsNext_AndDoesNotSet401()
        {
            var nextCalled = false;
            var middleware = new ApiKeyAuthenticationMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, ConfiguredKey);
            var context = NewContext("/api/comms/notify", apiKey: ConfiguredKey);

            await middleware.InvokeAsync(context).ConfigureAwait(false);

            Assert.IsTrue(nextCalled, "The correct key must let the request reach the action.");
            Assert.AreNotEqual(StatusCodes.Status401Unauthorized, context.Response.StatusCode,
                "The correct key must not be rejected.");
        }

        [TestMethod]
        public async Task NoKeyConfigured_Returns401_AndDoesNotCallNext()
        {
            var nextCalled = false;
            var middleware = new ApiKeyAuthenticationMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, configuredApiKey: string.Empty);
            var context = NewContext("/api/comms/notify", apiKey: null);

            await middleware.InvokeAsync(context).ConfigureAwait(false);

            Assert.AreEqual(StatusCodes.Status401Unauthorized, context.Response.StatusCode,
                "An unconfigured gate must fail closed: reject every /api/comms request with 401 until a key is set.");
            Assert.IsFalse(nextCalled,
                "An unconfigured gate must short-circuit before the action runs (never expose the control plane).");
        }

        // The webhook (own secret-token gate) and /health must never be gated by the API key. They stay
        // exempt because the middleware is mounted ONLY over /api/comms via UseWhen in Startup.Configure;
        // this asserts the exact mount predicate excludes those paths so the gate never sees them.
        [DataTestMethod]
        [DataRow("/webhook/telegram/telegram", false)]
        [DataRow("/health", false)]
        [DataRow("/", false)]
        [DataRow("/api/comms/notify", true)]
        [DataRow("/api/comms/requests", true)]
        public void MountPredicate_MatchesOnlyApiCommsPaths(string path, bool shouldBeGated)
        {
            // Mirrors the UseWhen predicate in Startup.Configure exactly.
            var isGated = new PathString(path).StartsWithSegments("/api/comms");

            Assert.AreEqual(shouldBeGated, isGated,
                $"Path '{path}' gating must be {shouldBeGated}; the webhook + health must stay exempt.");
        }

        private static DefaultHttpContext NewContext(string path, string apiKey)
        {
            var context = new DefaultHttpContext();
            context.Request.Path = path;
            if (apiKey != null)
            {
                context.Request.Headers[ApiKeyHeader] = apiKey;
            }

            return context;
        }
    }
}
