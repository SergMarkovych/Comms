using System.Net;
using System.Net.Http.Json;
using Comms.App.Abstractions;
using Comms.Tests.Business.Comms;
using Comms.Tests.TestSupport;
using CommsApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Integration
{
    // AB#714: couple the real /api/comms/topics route to channel routing through the FULL HTTP pipeline
    // (auth + GlobalExceptionHandler) — the direct-controller unit tests in CommsApiTests cannot exercise
    // the UnknownChannelException -> 400 mapping, so a handler refactor could silently regress it to 500.
    [TestClass]
    public class TopicChannelRoutingTests
    {
        private const string ApiKey = "topic-routing-test-api-key-0123456789";
        private const string ApiKeyHeader = "X-Comms-Api-Key";

        [TestCleanup]
        public void ClearEnvironmentOverrides()
        {
            Environment.SetEnvironmentVariable("Comms__SigningKey", null);
            Environment.SetEnvironmentVariable("Comms__ApiKey", null);
            TestChannelConfig.Clear();
        }

        private static WebApplicationFactory<Program> CreateFactory()
        {
            Environment.SetEnvironmentVariable(
                "Comms__SigningKey", "topic-routing-test-signing-key-0123456789");
            TestChannelConfig.SetValidWebhookDefaultChannel();
            Environment.SetEnvironmentVariable("Comms__ApiKey", ApiKey);

            return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");

                // Fake the unkeyed (default) topic service so the no-channel path succeeds without a real
                // Telegram client. The keyed per-channel services are left as registered, so an unknown
                // channelId resolves to none and ForumTopicFactory throws UnknownChannelException.
                builder.ConfigureServices(services =>
                {
                    services.AddSingleton<IForumTopicService>(new FakeForumTopicService());
                });
            });
        }

        private static HttpClient AuthenticatedClient(WebApplicationFactory<Program> factory)
        {
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add(ApiKeyHeader, ApiKey);
            return client;
        }

        [TestMethod]
        public async Task CreateTopic_UnknownChannelId_Returns400_ThroughPipeline()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            // Valid runId/name (passes [ApiController] validation) with an unregistered channelId — so the
            // only failure is the routing one: ForumTopicFactory.Get -> UnknownChannelException -> 400.
            var response = await client.PostAsJsonAsync(
                "/api/comms/topics",
                new { runId = "run-1", name = "topic", channelId = "no-such-channel" }).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"An unknown channelId must surface as a handled 400, not a raw 500; got {(int)response.StatusCode}.");
            Assert.AreEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType,
                "The 400 must be a handled RFC7807 problem (the GlobalExceptionHandler path).");

            // Distinguish the routing 400 from an [ApiController] validation 400: the exception-handler
            // ProblemDetails carries no "errors" map, whereas a ValidationProblemDetails would.
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var document = System.Text.Json.JsonDocument.Parse(body);
            Assert.IsFalse(document.RootElement.TryGetProperty("errors", out _),
                $"An unknown-channel 400 must be the exception-handler ProblemDetails, not a validation error map; body was: {body}");
        }

        [TestMethod]
        public async Task CreateTopic_NoChannelId_UsesDefaultService_NotBadRequest()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            var response = await client.PostAsJsonAsync(
                "/api/comms/topics",
                new { runId = "run-1", name = "topic" }).ConfigureAwait(false);

            Assert.AreNotEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"A valid no-channel CreateTopic must route to the default service, not 400; got {(int)response.StatusCode}.");
            Assert.AreNotEqual(HttpStatusCode.Unauthorized, response.StatusCode,
                "The configured API key must authenticate the request.");
        }

        [TestMethod]
        public async Task CreateTopic_EmptyChannelId_UsesDefaultService_NotBadRequest()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            // A present-but-empty channelId must normalize to null (default service), not hit
            // factory.Get("") -> UnknownChannelException -> 400.
            var response = await client.PostAsJsonAsync(
                "/api/comms/topics",
                new { runId = "run-1", name = "topic", channelId = "" }).ConfigureAwait(false);

            Assert.AreNotEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"An empty channelId must normalize to the default service, not 400; got {(int)response.StatusCode}.");
        }
    }
}
