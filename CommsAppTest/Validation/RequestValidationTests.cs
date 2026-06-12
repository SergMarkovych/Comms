using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Comms.App.Abstractions;
using Comms.Tests.Business.Comms;
using CommsApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Validation
{
    // HTTP-boundary input validation (AB#514): DataAnnotations on the request DTOs plus [Range] on the
    // wait query params surface as the [ApiController] auto-400 ValidationProblemDetails BEFORE the
    // action runs. These exercise the validation LAYER, distinct from the controllers' manual
    // null/whitespace backstop (which protects non-HTTP callers and is verified by the unit-level
    // CommsApiTests/InboxControllerTests that call the controllers directly).
    //
    // Self-contained config via environment variables (mirrors GlobalExceptionHandlerTests /
    // HealthCheckEndpointTests): Startup rebuilds its own ConfigurationRoot from appsettings.{Env}.json
    // plus env vars, the Development override is gitignored/absent on CI, and the tracked appsettings.json
    // leaves SigningKey/DefaultChannel/ApiKey empty. The control plane is closed-by-default, so a
    // configured ApiKey + the X-Comms-Api-Key header are required for the request to reach MVC validation
    // (authorization runs before model validation; an unauthenticated request would 401, not 400).
    [TestClass]
    public class RequestValidationTests
    {
        private const string ApiKey = "request-validation-test-api-key-0123456789";
        private const string ApiKeyHeader = "X-Comms-Api-Key";

        [TestCleanup]
        public void ClearEnvironmentOverrides()
        {
            Environment.SetEnvironmentVariable("Comms__SigningKey", null);
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Mode", null);
            Environment.SetEnvironmentVariable("Comms__ApiKey", null);
        }

        private static WebApplicationFactory<Program> CreateFactory()
        {
            Environment.SetEnvironmentVariable(
                "Comms__SigningKey", "request-validation-test-signing-key-0123456789");
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", "test");
            Environment.SetEnvironmentVariable("Comms__Channels__test__Mode", "Webhook");
            Environment.SetEnvironmentVariable("Comms__ApiKey", ApiKey);

            return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");

                // The "test" Webhook channel fails validation with empty BotToken/ChatId, so its keyed
                // INotificationChannel/IForumTopicService are never registered and CommsController can't
                // be constructed (a 500 before model validation ever runs). Substitute fakes keyed exactly
                // as the production factory looks them up so the request reaches the [ApiController] 400.
                builder.ConfigureServices(services =>
                {
                    services.AddKeyedSingleton<INotificationChannel>("test", new FakeNotificationChannel());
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
        public async Task Notify_EmptyText_Returns400_WithTextError()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            var response = await client.PostAsJsonAsync("/api/comms/notify", new { text = "" })
                .ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"An empty Text must fail [Required]/[StringLength] validation as 400; got {(int)response.StatusCode}.");
            await AssertHasErrorKeyAsync(response, "Text").ConfigureAwait(false);
        }

        [TestMethod]
        public async Task Notify_MissingText_Returns400_WithTextError()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            // No "text" property at all. The C# `required` modifier makes System.Text.Json reject the
            // payload during deserialization (before DataAnnotations run), so the 400 is keyed on the JSON
            // root "$" with a message naming the missing 'text' — still a ValidationProblemDetails 400.
            var response = await client.PostAsJsonAsync("/api/comms/notify", new { severity = "Info" })
                .ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"A missing Text must fail validation as 400; got {(int)response.StatusCode}.");
            await AssertValidationErrorMentionsAsync(response, "text").ConfigureAwait(false);
        }

        [TestMethod]
        public async Task Notify_TextOverCap_Returns400_WithTextError()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            var overCap = new string('x', 4097);
            var response = await client.PostAsJsonAsync("/api/comms/notify", new { text = overCap })
                .ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"Text over the 4096 cap must fail [StringLength] as 400; got {(int)response.StatusCode}.");
            await AssertHasErrorKeyAsync(response, "Text").ConfigureAwait(false);
        }

        [TestMethod]
        public async Task Notify_ValidText_DoesNotReturn400()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            var response = await client.PostAsJsonAsync("/api/comms/notify", new { text = "hello" })
                .ConfigureAwait(false);

            Assert.AreNotEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"A valid notify must pass validation (not 400); got {(int)response.StatusCode}.");
            Assert.AreNotEqual(HttpStatusCode.Unauthorized, response.StatusCode,
                "A valid notify with the configured key must authenticate (not 401).");
        }

        [TestMethod]
        public async Task CreateTopic_NameOverCap_Returns400_WithNameError()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            // A too-long name exercises the [StringLength] DataAnnotation path specifically. A blank name
            // would also 400 via the controller's manual guard, so this case isolates the annotation.
            var overCap = new string('n', 129);
            var response = await client.PostAsJsonAsync(
                "/api/comms/topics", new { runId = "run-7", name = overCap }).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"A Name over the 128 cap must fail [StringLength] as 400; got {(int)response.StatusCode}.");
            await AssertHasErrorKeyAsync(response, "Name").ConfigureAwait(false);
        }

        [TestMethod]
        public async Task CreateTopic_MissingName_Returns400_WithNameError()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            // No "name" property. The C# `required` modifier makes deserialization reject the payload
            // before the action's manual whitespace guard ever runs, producing a root-keyed 400 that
            // names the missing 'name' — the HTTP boundary rejects it, not the controller's backstop.
            var response = await client.PostAsJsonAsync(
                "/api/comms/topics", new { runId = "run-7" }).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"A missing Name must fail validation as 400; got {(int)response.StatusCode}.");
            await AssertValidationErrorMentionsAsync(response, "name").ConfigureAwait(false);
        }

        [TestMethod]
        public async Task InboxPoll_NegativeWait_Returns400()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            var response = await client.GetAsync("/api/comms/inbox?wait=-1").ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"A negative wait must fail [Range(0, int.MaxValue)] as 400; got {(int)response.StatusCode}.");
            await AssertHasErrorKeyAsync(response, "wait").ConfigureAwait(false);
        }

        [TestMethod]
        public async Task GetAnswer_NegativeWait_Returns400()
        {
            using var factory = CreateFactory();
            using var client = AuthenticatedClient(factory);

            var response = await client
                .GetAsync($"/api/comms/requests/{Guid.NewGuid()}/answer?wait=-1")
                .ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"A negative wait must fail [Range(0, int.MaxValue)] as 400; got {(int)response.StatusCode}.");
            await AssertHasErrorKeyAsync(response, "wait").ConfigureAwait(false);
        }

        // The [ApiController] auto-400 body is a ValidationProblemDetails whose "errors" is a
        // case-insensitive map of member name -> messages. Assert the expected key is present.
        private static async Task AssertHasErrorKeyAsync(HttpResponseMessage response, string expectedKey)
        {
            Assert.AreEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType,
                "A validation 400 must carry the RFC7807 problem+json content type.");

            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);

            Assert.IsTrue(document.RootElement.TryGetProperty("errors", out var errors),
                $"The ValidationProblemDetails must carry an 'errors' map; body was: {body}");

            var found = errors.EnumerateObject()
                .Any(p => string.Equals(p.Name, expectedKey, StringComparison.OrdinalIgnoreCase));

            Assert.IsTrue(found,
                $"The validation errors must include a key for '{expectedKey}'; body was: {body}");
        }

        // A weaker check for the missing-property cases: the `required` deserialization guard keys the
        // error on the JSON root "$" rather than the member name, so assert the response is a problem+json
        // 400 whose errors map mentions the field (by key or message text).
        private static async Task AssertValidationErrorMentionsAsync(
            HttpResponseMessage response, string field)
        {
            Assert.AreEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType,
                "A validation 400 must carry the RFC7807 problem+json content type.");

            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);

            Assert.IsTrue(document.RootElement.TryGetProperty("errors", out var errors),
                $"The ValidationProblemDetails must carry an 'errors' map; body was: {body}");

            var mentions = errors.EnumerateObject().Any(p =>
                p.Name.Contains(field, StringComparison.OrdinalIgnoreCase)
                || (p.Value.ValueKind == JsonValueKind.Array
                    && p.Value.EnumerateArray().Any(m =>
                        m.ValueKind == JsonValueKind.String
                        && m.GetString()!.Contains(field, StringComparison.OrdinalIgnoreCase))));

            Assert.IsTrue(mentions,
                $"The validation errors must mention '{field}'; body was: {body}");
        }
    }
}
