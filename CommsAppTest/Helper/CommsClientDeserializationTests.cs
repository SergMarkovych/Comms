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
    // Regression lock for the camelCase-string-enum deserialization bug: the Comms service serializes
    // enums as camelCase strings (JsonStringEnumConverter(CamelCase) in CommsApp/Startup.cs), so a real
    // answer comes back as "outcome":"answered". CommsClient must mirror that converter or every real
    // AskAsync round trip throws while reading the Answer. These tests drive CommsClient.AskAsync against
    // a stub handler whose answer body is serialized with the SERVICE's own options, so the wire format is
    // faithful and the test fails if the converter is dropped from CommsClient.
    [TestClass]
    public class CommsClientDeserializationTests
    {
        private static readonly Uri BaseAddress = new("http://localhost/");

        // Mirror of the Comms service's JSON convention (CommsApp/Startup.cs:28-34): web defaults plus a
        // camelCase string-enum converter. Used to produce response bodies that match the wire format.
        private static readonly JsonSerializerOptions ServiceOptions = new(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        [TestMethod]
        public async Task AskAsync_ServiceFaithfulAnsweredOutcome_DeserializesAsConfirmed()
        {
            var requestId = Guid.NewGuid();
            var answer = new Answer
            {
                RequestId = requestId,
                SelectedOption = YesNo.Confirm,
                AnsweredAtUtc = DateTimeOffset.UtcNow,
                Outcome = AnswerOutcome.Answered,
            };
            var answerBody = JsonSerializer.Serialize(answer, ServiceOptions);

            // Guard: the body must carry the camelCase string enum that broke the original client.
            StringAssert.Contains(answerBody, "\"outcome\":\"answered\"",
                $"Test setup must emit the service's camelCase string enum; got body '{answerBody}'.");

            var handler = new StubHttpMessageHandler((req, index, _) =>
                Task.FromResult(index == 0 ? Created(requestId) : Ok(answerBody)));
            var client = CreateClient(handler);

            var result = await client.AskAsync(Request(), CancellationToken.None).ConfigureAwait(false);

            Assert.IsNotNull(result, "AskAsync should return the resolved Answer.");
            Assert.AreEqual(AnswerOutcome.Answered, result.Outcome,
                $"camelCase string 'answered' should deserialize to AnswerOutcome.Answered; got {result.Outcome}.");
            Assert.IsTrue(result.IsConfirmed,
                "An Answered outcome selecting Confirm should report IsConfirmed == true.");
            Assert.AreEqual(requestId, result.RequestId,
                "Answer should carry the created request id.");
        }

        [TestMethod]
        public async Task AskAsync_ServiceFaithfulTimedOutOutcome_DeserializesAsNotConfirmed()
        {
            var requestId = Guid.NewGuid();
            var answer = new Answer
            {
                RequestId = requestId,
                SelectedOption = null,
                AnsweredAtUtc = DateTimeOffset.UtcNow,
                Outcome = AnswerOutcome.TimedOut,
            };
            var answerBody = JsonSerializer.Serialize(answer, ServiceOptions);

            // Guard: the multi-word enum is where camelCase vs PascalCase actually diverges.
            StringAssert.Contains(answerBody, "\"outcome\":\"timedOut\"",
                $"Test setup must emit the service's camelCase string enum; got body '{answerBody}'.");

            var handler = new StubHttpMessageHandler((req, index, _) =>
                Task.FromResult(index == 0 ? Created(requestId) : Ok(answerBody)));
            var client = CreateClient(handler);

            var result = await client.AskAsync(Request(), CancellationToken.None).ConfigureAwait(false);

            Assert.IsNotNull(result, "AskAsync should return the resolved Answer.");
            Assert.AreEqual(AnswerOutcome.TimedOut, result.Outcome,
                $"camelCase string 'timedOut' should deserialize to AnswerOutcome.TimedOut; got {result.Outcome}.");
            Assert.IsFalse(result.IsConfirmed,
                "A TimedOut outcome should report IsConfirmed == false.");
            Assert.AreEqual(requestId, result.RequestId,
                "Answer should carry the created request id.");
        }

        private static CommsClient CreateClient(StubHttpMessageHandler handler)
        {
            var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
            var options = Options.Create(new CommsClientOptions
            {
                BaseAddress = BaseAddress.ToString(),
                PollWaitSeconds = 0,
                MaxTotalWait = TimeSpan.FromSeconds(5),
                RetryBackoff = TimeSpan.FromMilliseconds(10),
            });

            return new CommsClient(httpClient, options);
        }

        private static HttpResponseMessage Created(Guid requestId)
        {
            return new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = JsonContent.Create(new CreatedRequestDto { RequestId = requestId }),
            };
        }

        private static HttpResponseMessage Ok(string answerJson)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answerJson, System.Text.Encoding.UTF8, "application/json"),
            };
        }

        private static ApprovalRequest Request()
        {
            return new ApprovalRequest
            {
                Question = "Approve deploy?",
                ChannelId = "telegram",
                Choices = YesNo.Choices,
                Severity = Severity.Warning,
            };
        }
    }
}
