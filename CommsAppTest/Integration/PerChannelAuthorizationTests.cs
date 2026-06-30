using System.Net;
using System.Net.Http.Json;
using Comms.App.Abstractions;
using Comms.Models;
using CommsApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Integration
{
    // AB#718: per-channel API keys end-to-end through the REAL HTTP pipeline (auth handler issues the
    // channel claim; the controllers enforce it). Two channels, each with its own ApiKey, plus the admin
    // key. The admin key reaches every channel; a per-channel key reaches ONLY its own channel and never
    // the all-channels operation. Self-contained config via env vars (mirrors TopicChannelRoutingTests).
    [TestClass]
    public class PerChannelAuthorizationTests
    {
        private const string ApiKeyHeader = "X-Comms-Api-Key";
        private const string AdminKey = "admin-key-0123456789-abcdefABCDEF";
        private const string KeyA = "channel-a-key-0123456789-abcdef";
        private const string KeyB = "channel-b-key-0123456789-abcdef";
        private const string ChannelA = "cha";
        private const string ChannelB = "chb";

        [TestCleanup]
        public void ClearEnvironmentOverrides()
        {
            Environment.SetEnvironmentVariable("Comms__SigningKey", null);
            Environment.SetEnvironmentVariable("Comms__ApiKey", null);
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", null);
            Environment.SetEnvironmentVariable("Comms__Store", null);
            ClearChannel(ChannelA);
            ClearChannel(ChannelB);
        }

        [TestMethod]
        public async Task ChannelKey_PollsForeignChannel_Returns403()
        {
            using var factory = CreateFactory();
            using var client = ClientWithKey(factory, KeyA);

            var response = await client.GetAsync($"/api/comms/inbox?channelId={ChannelB}").ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode,
                $"Channel-A's key polling channel B must be 403; got {(int)response.StatusCode}.");
        }

        [TestMethod]
        public async Task ChannelKey_PollsOwnChannel_NotForbidden()
        {
            using var factory = CreateFactory();
            using var client = ClientWithKey(factory, KeyA);

            var response = await client.GetAsync($"/api/comms/inbox?channelId={ChannelA}&wait=0").ConfigureAwait(false);

            Assert.AreNotEqual(HttpStatusCode.Forbidden, response.StatusCode,
                $"Channel-A's key polling its OWN channel must not be 403; got {(int)response.StatusCode}.");
            Assert.AreNotEqual(HttpStatusCode.Unauthorized, response.StatusCode,
                "A valid channel key must authenticate (not 401).");
        }

        [TestMethod]
        public async Task ChannelKey_PollsAllChannels_Returns403()
        {
            using var factory = CreateFactory();
            using var client = ClientWithKey(factory, KeyA);

            var response = await client.GetAsync("/api/comms/inbox?wait=0").ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode,
                $"A per-channel key may not run the admin-only all-channels poll; got {(int)response.StatusCode}.");
        }

        [TestMethod]
        public async Task AdminKey_PollsAllChannels_NotForbidden()
        {
            using var factory = CreateFactory();
            using var client = ClientWithKey(factory, AdminKey);

            var response = await client.GetAsync("/api/comms/inbox?wait=0").ConfigureAwait(false);

            Assert.AreNotEqual(HttpStatusCode.Forbidden, response.StatusCode,
                $"The admin key must be allowed the all-channels poll; got {(int)response.StatusCode}.");
            Assert.AreNotEqual(HttpStatusCode.Unauthorized, response.StatusCode,
                "The admin key must authenticate (not 401).");
        }

        [TestMethod]
        public async Task ChannelKey_CreatesTopicInForeignChannel_Returns403()
        {
            using var factory = CreateFactory();
            using var client = ClientWithKey(factory, KeyA);

            var response = await client.PostAsJsonAsync(
                "/api/comms/topics",
                new { runId = "run-1", name = "topic", channelId = ChannelB }).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode,
                $"Channel-A's key creating a topic in channel B must be 403; got {(int)response.StatusCode}.");
        }

        [TestMethod]
        public async Task ChannelKey_GetStatusForForeignChannelRequest_Returns404()
        {
            using var factory = CreateFactory();
            var id = await SeedRequestAsync(factory, ChannelB).ConfigureAwait(false);
            using var client = ClientWithKey(factory, KeyA);

            var response = await client.GetAsync($"/api/comms/requests/{id}").ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode,
                $"Channel-A reading a channel-B request must be an indistinguishable 404; got {(int)response.StatusCode}.");
        }

        [TestMethod]
        public async Task ChannelKey_GetStatusForOwnChannelRequest_NotFoundNotReturned()
        {
            using var factory = CreateFactory();
            var id = await SeedRequestAsync(factory, ChannelA).ConfigureAwait(false);
            using var client = ClientWithKey(factory, KeyA);

            var response = await client.GetAsync($"/api/comms/requests/{id}").ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
                $"Channel-A reading its OWN channel request must succeed (200); got {(int)response.StatusCode}.");
        }

        [TestMethod]
        public async Task AdminKey_GetStatusForAnyChannelRequest_NotFoundNotReturned()
        {
            using var factory = CreateFactory();
            var id = await SeedRequestAsync(factory, ChannelB).ConfigureAwait(false);
            using var client = ClientWithKey(factory, AdminKey);

            var response = await client.GetAsync($"/api/comms/requests/{id}").ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
                $"The admin key must read any channel's request (200); got {(int)response.StatusCode}.");
        }

        [TestMethod]
        public async Task ChannelKey_GetAnswerForForeignChannelRequest_Returns404()
        {
            using var factory = CreateFactory();
            var id = await SeedRequestAsync(factory, ChannelB).ConfigureAwait(false);
            using var client = ClientWithKey(factory, KeyA);

            var response = await client.GetAsync($"/api/comms/requests/{id}/answer?wait=0").ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode,
                $"Channel-A awaiting a channel-B answer must be 404 before the long-poll; got {(int)response.StatusCode}.");
        }

        [TestMethod]
        public async Task ChannelKey_GetAnswerForOwnChannelRequest_NotForbidden()
        {
            using var factory = CreateFactory();
            var id = await SeedRequestAsync(factory, ChannelA).ConfigureAwait(false);
            using var client = ClientWithKey(factory, KeyA);

            var response = await client.GetAsync($"/api/comms/requests/{id}/answer?wait=0").ConfigureAwait(false);

            // Pending => 204; the point is it is NOT the 404 gate and NOT 403.
            Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode,
                $"Channel-A awaiting its OWN channel answer must reach the poll (pending -> 204); got {(int)response.StatusCode}.");
        }

        private static WebApplicationFactory<Program> CreateFactory()
        {
            Environment.SetEnvironmentVariable(
                "Comms__SigningKey", "per-channel-auth-test-signing-key-0123456789");
            Environment.SetEnvironmentVariable("Comms__ApiKey", AdminKey);
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", ChannelA);
            // InMemory store so the GetStatus/GetAnswer tests can seed a pending row via the same singleton
            // the request pipeline reads, without standing up a real channel to send through.
            Environment.SetEnvironmentVariable("Comms__Store", "InMemory");
            SetChannel(ChannelA, KeyA);
            SetChannel(ChannelB, KeyB);

            return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
            });
        }

        // Persist a pending approval row stamped with channelId directly via the store (the same InMemory
        // singleton the controller reads), bypassing the channel send so no real transport is needed.
        private static async Task<Guid> SeedRequestAsync(WebApplicationFactory<Program> factory, string channelId)
        {
            var id = Guid.NewGuid();
            using var scope = factory.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IPendingRequestStore>();
            var request = new ApprovalRequest { RequestId = id, Question = "seeded?", ChannelId = channelId };
            await store.SaveAsync(request, $"token-{id:N}", CancellationToken.None).ConfigureAwait(false);
            return id;
        }

        private static HttpClient ClientWithKey(WebApplicationFactory<Program> factory, string key)
        {
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add(ApiKeyHeader, key);
            return client;
        }

        // A complete Webhook channel (so it registers and the all-channel validator accepts it) plus an
        // ApiKey, the per-channel credential under test. Env-var supplied, exactly as a deploy injects it.
        private static void SetChannel(string channelId, string apiKey)
        {
            var prefix = $"Comms__Channels__{channelId}__";
            Environment.SetEnvironmentVariable(prefix + "Mode", "Webhook");
            Environment.SetEnvironmentVariable(prefix + "Settings__BotToken", $"123456:TOKEN-{channelId}");
            Environment.SetEnvironmentVariable(prefix + "Settings__ChatId", "555");
            Environment.SetEnvironmentVariable(
                prefix + "Settings__WebhookUrl", $"https://example.invalid/webhook-{channelId}");
            Environment.SetEnvironmentVariable(
                prefix + "Settings__WebhookSecretToken", $"webhook-secret-{channelId}");
            Environment.SetEnvironmentVariable(prefix + "Settings__ApiKey", apiKey);
        }

        private static void ClearChannel(string channelId)
        {
            var prefix = $"Comms__Channels__{channelId}__";
            Environment.SetEnvironmentVariable(prefix + "Mode", null);
            Environment.SetEnvironmentVariable(prefix + "Settings__BotToken", null);
            Environment.SetEnvironmentVariable(prefix + "Settings__ChatId", null);
            Environment.SetEnvironmentVariable(prefix + "Settings__WebhookUrl", null);
            Environment.SetEnvironmentVariable(prefix + "Settings__WebhookSecretToken", null);
            Environment.SetEnvironmentVariable(prefix + "Settings__ApiKey", null);
        }
    }
}
