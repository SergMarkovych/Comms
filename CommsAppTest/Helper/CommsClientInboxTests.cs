using System.Collections.Generic;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Comms.Dto;
using Comms.Helper;
using Comms.Models;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Helper
{
    // Client side of the owner->AQueen inbox long-poll (ADR-0007, AB#363). Drives the REAL CommsClient
    // against a stub primary handler so the request line, headers, and InboxPollResult deserialization are
    // all under test with no mocks. Stub bodies are serialized with the SERVICE's own JSON options so the
    // wire format (camelCase string enums, e.g. "kind":"goal") is faithful to what the service emits.
    [TestClass]
    public class CommsClientInboxTests
    {
        private const string ApiKeyHeader = "X-Comms-Api-Key";
        private static readonly Uri BaseAddress = new("https://comms.test/");

        private static readonly JsonSerializerOptions ServiceOptions = new(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        [TestMethod]
        public async Task PollInboxAsync_200WithMessages_ReturnsMessagesAndCursor()
        {
            // Retrieve
            var envelope = new InboxPollResult
            {
                Messages =
                [
                    new InboundMessage
                    {
                        RunId = "run-1",
                        Kind = InboundKind.Goal,
                        Text = "ship it",
                        ReceivedAtUtc = DateTimeOffset.UtcNow,
                    },
                ],
                NextCursor = "7",
            };
            var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(Ok(envelope)));
            var client = CreateClient(handler);

            // Capture
            var result = await client.PollInboxAsync(after: "3", CancellationToken.None).ConfigureAwait(false);

            // Action is the poll above; Assert on its content
            Assert.IsNotNull(result, "A 200 should deserialize into an InboxPollResult.");
            Assert.AreEqual("7", result.NextCursor, $"Cursor should echo the server's NextCursor; got '{result.NextCursor}'.");
            Assert.AreEqual(1, result.Messages.Count, $"The single delivered message should survive; got {result.Messages.Count}.");
            Assert.AreEqual("run-1", result.Messages[0].RunId, $"RunId should round-trip; got '{result.Messages[0].RunId}'.");
            Assert.AreEqual("ship it", result.Messages[0].Text, $"Text should round-trip; got '{result.Messages[0].Text}'.");
            Assert.AreEqual(InboundKind.Goal, result.Messages[0].Kind,
                $"camelCase string 'goal' should deserialize to InboundKind.Goal; got {result.Messages[0].Kind}.");
        }

        // AB#840: the consumer resolves an out-of-topic /answer by RunShortId, so the field must survive
        // the wire into the helper's InboundMessage.
        [TestMethod]
        public async Task PollInboxAsync_AnswerWithRunShortId_RoundTripsShortId()
        {
            var envelope = new InboxPollResult
            {
                Messages =
                [
                    new InboundMessage
                    {
                        RunId = "minted-correlation",
                        Kind = InboundKind.Answer,
                        Text = "01K2ABCD use option two",
                        RunShortId = "01K2ABCD",
                        ChannelId = "project-a",
                    },
                ],
                NextCursor = "8",
            };
            var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(Ok(envelope)));
            var client = CreateClient(handler);

            var result = await client.PollInboxAsync(after: "7", CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, result.Messages.Count, "The single delivered answer should survive.");
            Assert.AreEqual("01K2ABCD", result.Messages[0].RunShortId,
                $"RunShortId should round-trip; got '{result.Messages[0].RunShortId}'.");
            Assert.AreEqual("01K2ABCD use option two", result.Messages[0].Text, "The verbatim answer text should round-trip.");
        }

        [TestMethod]
        public async Task PollInboxAsync_204NoContent_ReturnsEmptyResultWithCursorUnchanged()
        {
            // Retrieve
            var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
            var client = CreateClient(handler);

            // Capture
            var result = await client.PollInboxAsync(after: "42", CancellationToken.None).ConfigureAwait(false);

            // Assert
            Assert.IsNotNull(result, "A 204 should yield a non-null empty result, not null.");
            Assert.AreEqual(0, result.Messages.Count, $"A 204 means no new messages; got {result.Messages.Count}.");
            Assert.AreEqual("42", result.NextCursor,
                $"A 204 must leave the cursor unchanged so the caller re-polls from the same spot; got '{result.NextCursor}'.");
        }

        [TestMethod]
        public async Task PollInboxAsync_SendsAfterAndWaitQueryParams()
        {
            // Retrieve
            var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
            var client = CreateClient(handler, pollWaitSeconds: 25);

            // Capture
            await client.PollInboxAsync(after: "9", CancellationToken.None).ConfigureAwait(false);

            // Assert
            Assert.IsTrue(handler.Received.TryDequeue(out var sent), "Exactly one request should have been issued.");
            Assert.AreEqual(HttpMethod.Get, sent.Method, $"Inbox poll should GET; got {sent.Method}.");
            var uri = sent.Uri.ToString();
            StringAssert.Contains(uri, "/api/comms/inbox", $"Poll should hit the inbox endpoint; got '{uri}'.");
            StringAssert.Contains(uri, "after=9", $"The after cursor should ride the query string; got '{uri}'.");
            StringAssert.Contains(uri, "wait=25", $"The configured PollWaitSeconds should ride the query string; got '{uri}'.");
        }

        [TestMethod]
        public async Task PollInboxAsync_ApiKeyConfigured_SendsApiKeyHeader()
        {
            // Retrieve
            string capturedKey = null;
            var handler = new StubHttpMessageHandler((req, _, _) =>
            {
                capturedKey = req.Headers.TryGetValues(ApiKeyHeader, out var values)
                    ? string.Join(",", values)
                    : null;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            });
            var client = CreateClient(handler, apiKey: "inbox-key");

            // Capture
            await client.PollInboxAsync(after: "0", CancellationToken.None).ConfigureAwait(false);

            // Assert
            Assert.AreEqual("inbox-key", capturedKey,
                "A configured ApiKey must ride on the inbox poll as X-Comms-Api-Key.");
        }

        private static CommsClient CreateClient(
            StubHttpMessageHandler handler,
            int pollWaitSeconds = 30,
            string apiKey = "")
        {
            var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };

            // Mirror AddCommsClient's header wiring: the configured ApiKey is attached on the HttpClient's
            // DefaultRequestHeaders, not added per-call by CommsClient.
            if (!string.IsNullOrEmpty(apiKey))
            {
                httpClient.DefaultRequestHeaders.Add(ApiKeyHeader, apiKey);
            }

            var options = Options.Create(new CommsClientOptions
            {
                BaseAddress = BaseAddress.ToString(),
                ApiKey = apiKey,
                PollWaitSeconds = pollWaitSeconds,
                MaxTotalWait = TimeSpan.FromSeconds(30),
                RetryBackoff = TimeSpan.FromMilliseconds(1),
            });

            return new CommsClient(httpClient, options);
        }

        private static HttpResponseMessage Ok(InboxPollResult envelope)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(envelope, options: ServiceOptions),
            };
        }
    }
}
