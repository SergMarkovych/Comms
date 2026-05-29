using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Comms.Dto;
using Comms.Helper;
using Comms.Models;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Helper
{
    [TestClass]
    public class CommsClientTests
    {
        private static readonly Uri BaseAddress = new("https://comms.test/");

        // Mirror of the Comms service's JSON convention (CommsApp/Startup.cs:28-34): web defaults plus a
        // camelCase string-enum converter. Stub response bodies must use this so the wire format is faithful
        // to what the real service emits (e.g. "outcome":"answered", not the numeric "outcome":0 a no-options
        // serialize would produce). A non-faithful body is why these tests stayed green while the client was
        // broken against real responses.
        private static readonly JsonSerializerOptions ServiceOptions = new(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        [TestMethod]
        public async Task NotifyAsync_PostsNotifyEndpoint_WithMessageBody()
        {
            var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)));
            var client = CreateClient(handler);
            var message = new NotifyMessage { Text = "Deployment finished.", ChannelId = "telegram" };

            await client.NotifyAsync(message, CancellationToken.None).ConfigureAwait(false);

            Assert.IsTrue(handler.Received.TryDequeue(out var sent),
                "Exactly one request should have been issued.");
            Assert.AreEqual(HttpMethod.Post, sent.Method,
                $"Notify should POST; got {sent.Method}.");
            Assert.AreEqual("https://comms.test/api/comms/notify", sent.Uri.ToString(),
                $"Notify should hit the notify endpoint; got '{sent.Uri}'.");
            StringAssert.Contains(sent.Body, "Deployment finished.",
                $"Notify body should carry the message text; got '{sent.Body}'.");
        }

        [TestMethod]
        public async Task AskAsync_CreatesRequest_ThenLongPolls_ReturnsAnswerAfter204()
        {
            var requestId = Guid.NewGuid();
            var handler = new StubHttpMessageHandler((req, index, ct) =>
                ScriptCreateThen(requestId, req, index,
                    Pending(),                 // first GET: still pending
                    Answered(requestId)));     // second GET: resolved
            var client = CreateClient(handler);

            var answer = await client.AskAsync(Request("Approve deploy?"), CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsNotNull(answer, "AskAsync should return the resolved Answer.");
            Assert.AreEqual(requestId, answer.RequestId,
                "Answer should carry the created request id.");
            Assert.AreEqual(AnswerOutcome.Answered, answer.Outcome,
                $"Outcome should be Answered; got {answer.Outcome}.");
            Assert.AreEqual(YesNo.Confirm.Id, answer.SelectedOption.Id,
                $"Selected option should be Confirm; got '{answer.SelectedOption?.Id}'.");

            var requests = handler.Received.ToArray();
            Assert.AreEqual(3, requests.Length,
                $"Expected POST + two GETs (re-poll after 204); got {requests.Length}.");
            Assert.AreEqual(HttpMethod.Post, requests[0].Method,
                "First call should create the request.");
            StringAssert.EndsWith(requests[0].Uri.ToString(), "/api/comms/requests",
                $"Create should hit the requests endpoint; got '{requests[0].Uri}'.");
            Assert.AreEqual(HttpMethod.Get, requests[1].Method, "Second call should poll.");
            StringAssert.Contains(requests[1].Uri.ToString(), $"/api/comms/requests/{requestId}/answer",
                $"Poll should target the answer endpoint; got '{requests[1].Uri}'.");
            Assert.AreEqual(HttpMethod.Get, requests[2].Method, "Third call should re-poll after 204.");
        }

        [TestMethod]
        public async Task AskAsync_TransientErrorMidPoll_RetriesAndReturnsAnswer()
        {
            var requestId = Guid.NewGuid();
            var handler = new StubHttpMessageHandler((req, index, ct) =>
            {
                if (index == 0)
                {
                    return CreatedResponse(requestId);
                }

                // First poll throws a transient connection failure; the client must re-issue the GET.
                if (index == 1)
                {
                    throw new HttpRequestException("connection reset");
                }

                // Second poll returns a 503; still transient — re-poll.
                if (index == 2)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                }

                return Task.FromResult(Answered(requestId));
            });
            var client = CreateClient(handler, backoff: TimeSpan.FromMilliseconds(1));

            var answer = await client.AskAsync(Request("Approve deploy?"), CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsNotNull(answer, "AskAsync should survive transient failures and return the Answer.");
            Assert.AreEqual(requestId, answer.RequestId, "Answer should carry the created request id.");
            Assert.AreEqual(AnswerOutcome.Answered, answer.Outcome,
                $"Outcome should be Answered; got {answer.Outcome}.");
            Assert.AreEqual(4, handler.Received.Count,
                $"Expected POST + 3 GETs (throw, 503, ok); got {handler.Received.Count}.");
        }

        [TestMethod]
        public async Task AskAsync_CancellationDuringPoll_ThrowsOperationCanceled()
        {
            var requestId = Guid.NewGuid();
            using var cts = new CancellationTokenSource();
            var handler = new StubHttpMessageHandler((req, index, ct) =>
            {
                if (index == 0)
                {
                    return CreatedResponse(requestId);
                }

                // Cancel as soon as the first poll is observed, then honor the token like a real handler.
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(Pending());
            });
            var client = CreateClient(handler);

            await Assert.ThrowsExactlyAsync<TaskCanceledException>(
                async () => await client.AskAsync(Request("Approve deploy?"), cts.Token).ConfigureAwait(false))
                .ConfigureAwait(false);
        }

        private static CommsClient CreateClient(StubHttpMessageHandler handler, TimeSpan? backoff = null)
        {
            var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
            var options = Options.Create(new CommsClientOptions
            {
                BaseAddress = BaseAddress.ToString(),
                PollWaitSeconds = 1,
                MaxTotalWait = TimeSpan.FromSeconds(30),
                RetryBackoff = backoff ?? TimeSpan.FromMilliseconds(1),
            });

            return new CommsClient(httpClient, options);
        }

        private static async Task<HttpResponseMessage> ScriptCreateThen(
            Guid requestId,
            HttpRequestMessage request,
            int index,
            params HttpResponseMessage[] pollResponses)
        {
            if (index == 0)
            {
                return await CreatedResponse(requestId).ConfigureAwait(false);
            }

            var pollIndex = index - 1;
            return pollIndex < pollResponses.Length
                ? pollResponses[pollIndex]
                : pollResponses[^1];
        }

        private static Task<HttpResponseMessage> CreatedResponse(Guid requestId)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = JsonContent.Create(new CreatedRequestDto { RequestId = requestId }, options: ServiceOptions),
            };
            return Task.FromResult(response);
        }

        private static HttpResponseMessage Pending()
        {
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        private static HttpResponseMessage Answered(Guid requestId)
        {
            var answer = new Answer
            {
                RequestId = requestId,
                SelectedOption = YesNo.Confirm,
                AnsweredAtUtc = DateTimeOffset.UtcNow,
                Outcome = AnswerOutcome.Answered,
            };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(answer, options: ServiceOptions),
            };
        }

        private static ApprovalRequest Request(string question)
        {
            return new ApprovalRequest
            {
                Question = question,
                ChannelId = "telegram",
                Choices = YesNo.Choices,
                Severity = Severity.Warning,
            };
        }
    }
}
