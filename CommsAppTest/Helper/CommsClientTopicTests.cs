using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Comms.Dto;
using Comms.Helper;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Helper
{
    // Client side of per-run forum-topic addressing (ADR-0007 item 3, AB#453 T1). Drives the REAL
    // CommsClient against a stub primary handler so the request line, headers, and CreateTopicResult
    // deserialization are under test with no mocks — the CommsClient serialization seam is this
    // codebase's documented failure point (the camelCase string-enum bug), so the round-trip is asserted
    // on the wire, not just the happy-path return.
    [TestClass]
    public class CommsClientTopicTests
    {
        private const string ApiKeyHeader = "X-Comms-Api-Key";
        private static readonly Uri BaseAddress = new("https://comms.test/");

        [TestMethod]
        public async Task CreateTopicAsync_200_ReturnsMessageThreadId()
        {
            // Retrieve
            var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(Ok(new CreateTopicResult { MessageThreadId = 4242 })));
            var client = CreateClient(handler);

            // Capture
            var result = await client.CreateTopicAsync("run-1", "run-1 conversation", CancellationToken.None)
                .ConfigureAwait(false);

            // Assert
            Assert.IsTrue(result.IsSuccess, "A 200 with a CreateTopicResult body should succeed.");
            Assert.AreEqual(4242, result.Value,
                $"MessageThreadId should round-trip from the response body; got '{result.Value}'.");
        }

        [TestMethod]
        public async Task CreateTopicAsync_PostsRunIdAndNameToTopicsEndpoint()
        {
            // Retrieve
            var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(Ok(new CreateTopicResult { MessageThreadId = 1 })));
            var client = CreateClient(handler);

            // Capture
            await client.CreateTopicAsync("run-7", "ship the thing", CancellationToken.None).ConfigureAwait(false);

            // Assert
            Assert.IsTrue(handler.Received.TryDequeue(out var sent), "Exactly one request should have been issued.");
            Assert.AreEqual(HttpMethod.Post, sent.Method, $"Topic creation should POST; got {sent.Method}.");
            StringAssert.Contains(sent.Uri.ToString(), "/api/comms/topics",
                $"Create should hit the topics endpoint; got '{sent.Uri}'.");
            StringAssert.Contains(sent.Body, "run-7", $"RunId should ride the request body; got '{sent.Body}'.");
            StringAssert.Contains(sent.Body, "ship the thing", $"Name should ride the request body; got '{sent.Body}'.");
        }

        [TestMethod]
        public async Task CreateTopicAsync_ApiKeyConfigured_SendsApiKeyHeader()
        {
            // Retrieve
            string capturedKey = null;
            var handler = new StubHttpMessageHandler((req, _, _) =>
            {
                capturedKey = req.Headers.TryGetValues(ApiKeyHeader, out var values)
                    ? string.Join(",", values)
                    : null;
                return Task.FromResult(Ok(new CreateTopicResult { MessageThreadId = 1 }));
            });
            var client = CreateClient(handler, apiKey: "topic-key");

            // Capture
            await client.CreateTopicAsync("run-1", "x", CancellationToken.None).ConfigureAwait(false);

            // Assert
            Assert.AreEqual("topic-key", capturedKey,
                "A configured ApiKey must ride on topic creation as X-Comms-Api-Key.");
        }

        [TestMethod]
        public async Task CreateTopicAsync_NonSuccessStatus_ReturnsFailure()
        {
            // Retrieve
            var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
            var client = CreateClient(handler);

            // Capture
            var result = await client.CreateTopicAsync("run-1", "x", CancellationToken.None).ConfigureAwait(false);

            // Assert
            Assert.IsFalse(result.IsSuccess, "A non-2xx response must surface as a failed Result, not a thrown exception.");
        }

        [TestMethod]
        public async Task CloseTopicAsync_PostsToCloseEndpoint_AndSucceedsOn2xx()
        {
            // Retrieve
            var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)));
            var client = CreateClient(handler);

            // Capture
            var result = await client.CloseTopicAsync(4242, CancellationToken.None).ConfigureAwait(false);

            // Assert
            Assert.IsTrue(result.IsSuccess, "A 2xx close should succeed.");
            Assert.IsTrue(handler.Received.TryDequeue(out var sent), "Exactly one request should have been issued.");
            Assert.AreEqual(HttpMethod.Post, sent.Method, $"Close should POST; got {sent.Method}.");
            StringAssert.Contains(sent.Uri.ToString(), "/api/comms/topics/4242/close",
                $"Close should target the specific thread's close action; got '{sent.Uri}'.");
        }

        [TestMethod]
        public async Task CloseTopicAsync_NonSuccessStatus_ReturnsFailure()
        {
            // Retrieve
            var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
            var client = CreateClient(handler);

            // Capture
            var result = await client.CloseTopicAsync(99, CancellationToken.None).ConfigureAwait(false);

            // Assert
            Assert.IsFalse(result.IsSuccess, "A non-2xx close must surface as a failed Result.");
        }

        private static CommsClient CreateClient(StubHttpMessageHandler handler, string apiKey = "")
        {
            var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };

            // Mirror AddCommsClient's header wiring: the configured ApiKey rides on the HttpClient's
            // DefaultRequestHeaders, not per-call by CommsClient.
            if (!string.IsNullOrEmpty(apiKey))
            {
                httpClient.DefaultRequestHeaders.Add(ApiKeyHeader, apiKey);
            }

            var options = Options.Create(new CommsClientOptions
            {
                BaseAddress = BaseAddress.ToString(),
                ApiKey = apiKey,
                PollWaitSeconds = 30,
                MaxTotalWait = TimeSpan.FromSeconds(30),
                RetryBackoff = TimeSpan.FromMilliseconds(1),
            });

            return new CommsClient(httpClient, options);
        }

        private static HttpResponseMessage Ok(CreateTopicResult body)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            };
        }
    }
}
