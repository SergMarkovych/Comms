using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Comms.App.Abstractions;
using Comms.Tests.Business.Comms;
using Comms.Tests.TestSupport;
using CommsApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Middleware
{
    // The "unknown channelId -> 400" guarantee rests on GlobalExceptionHandler mapping
    // UnknownChannelException to 400 (GlobalExceptionHandler.cs Map). GlobalExceptionHandlerTests
    // proves that mapping against a SYNTHETIC test-only endpoint, so a refactor of the real
    // request path (CommsFacade.Notify -> ChannelFactory.Get, which is what actually throws the
    // exception in production) could swallow it and silently regress the route to 500 with every
    // existing test still green. These couple a REAL production route to that mapping through the
    // full HTTP pipeline (WebApplicationFactory, real ChannelFactory, no direct controller call).
    //
    // Note on the route: the channelId -> UnknownChannelException -> 400 flow lives on
    // /api/comms/notify (and /api/comms/requests) via CommsFacade.ResolveChannelId +
    // ChannelFactory.Get, NOT on /api/comms/topics. The topics DTO (CreateTopicRequest) carries no
    // channelId and the topics action resolves an unkeyed IForumTopicService bound to the
    // DefaultChannel, so it never reaches ChannelFactory and cannot raise UnknownChannelException.
    //
    // Self-contained config via environment variables (mirrors GlobalExceptionHandlerTests /
    // RequestValidationTests): Startup rebuilds its own ConfigurationRoot from appsettings.{Env}.json
    // plus env vars, the tracked appsettings.json leaves SigningKey/DefaultChannel/ApiKey empty, and
    // the control plane is closed-by-default, so the configured ApiKey + X-Comms-Api-Key header are
    // required for the request to reach the controller (authorization runs before the action). The
    // "test" channel carries complete Webhook settings so the host builds (AB#522); the fake
    // INotificationChannel keyed "test" overrides the real Telegram channel so the default-resolution
    // success path never builds or contacts a real Telegram client.
    [TestClass]
    public class UnknownChannelPipelineTests
    {
        private const string ApiKey = "unknown-channel-pipeline-test-api-key-0123456789";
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
                "Comms__SigningKey", "unknown-channel-pipeline-test-signing-key-0123456789");
            TestChannelConfig.SetValidWebhookDefaultChannel();
            Environment.SetEnvironmentVariable("Comms__ApiKey", ApiKey);

            return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");

                // The fake INotificationChannel keyed "test" (the DefaultChannel) lets the
                // default-resolution success path complete without a real Telegram client. The real
                // ChannelFactory is left in place so resolving an unregistered key genuinely throws
                // UnknownChannelException through the production code path. IForumTopicService is
                // faked only because CommsController takes it as a constructor dependency.
                builder.ConfigureServices(services =>
                {
                    services.AddKeyedSingleton<INotificationChannel>(
                        TestChannelConfig.ChannelId, new FakeNotificationChannel());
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
        public async Task Notify_UnknownChannelId_Returns400_FromExceptionHandler()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            var response = await client
                .PostAsJsonAsync("/api/comms/notify", new { text = "hello", channelId = "does-not-exist" })
                .ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"An unknown channelId must surface as 400 via the exception handler; got {(int)response.StatusCode}.");
            Assert.AreEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType,
                "A 400 from the exception handler must carry the RFC7807 problem+json content type.");

            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            Assert.IsTrue(root.TryGetProperty("status", out var status) && status.GetInt32() == 400,
                $"The ProblemDetails status must be 400; body was: {body}");

            // The GlobalExceptionHandler ProblemDetails carries no "errors" map. A ValidationProblemDetails
            // 400 (the [ApiController] auto-400) would, so its absence proves the 400 came from the
            // exception-handler mapping of UnknownChannelException, not from model validation.
            Assert.IsFalse(root.TryGetProperty("errors", out _),
                $"The 400 must be the handler's ProblemDetails (no validation 'errors' map); body was: {body}");
        }

        [TestMethod]
        public async Task Notify_EmptyChannelId_ResolvesDefaultChannel_Returns202()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            var response = await client
                .PostAsJsonAsync("/api/comms/notify", new { text = "hello", channelId = "" })
                .ConfigureAwait(false);

            Assert.AreNotEqual(HttpStatusCode.BadRequest, response.StatusCode,
                "An empty channelId must resolve the DefaultChannel, not 400 on unknown-channel.");
            Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode,
                $"A notify that resolves the default channel must return 202 Accepted; got {(int)response.StatusCode}.");
        }
    }
}
