using Comms.App.Abstractions;
using Comms.App.Business.Comms;
using Comms.App.Controllers;
using Comms.App.Engine;
using Comms.Dto;
using Comms.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Business.Comms
{
    [TestClass]
    public class CommsApiTests
    {
        private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(300);

        private CommsTestHost _host;
        private ICommsFacade _facade;
        private IApprovalEngine _engine;
        private ICorrelationTokenService _tokenService;
        private CommsController _controller;
        private StubForumTopicFactory _topicFactory;

        [TestInitialize]
        public void Initialize()
        {
            _host = new CommsTestHost();
            _facade = _host.GetRequiredService<ICommsFacade>();
            _engine = _host.GetRequiredService<IApprovalEngine>();
            _tokenService = _host.GetRequiredService<ICorrelationTokenService>();
            _topicFactory = new StubForumTopicFactory(_host.FakeForumTopics);
            _controller = new CommsController(_facade, _host.FakeForumTopics, _topicFactory)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            };
        }

        [TestMethod]
        public async Task CreateTopic_WithChannelId_RoutesThroughFactory()
        {
            var request = new CreateTopicRequest { RunId = "run-1", Name = "topic", ChannelId = "project-x" };

            var result = await _controller.CreateTopic(request).ConfigureAwait(false);

            Assert.IsInstanceOfType<OkObjectResult>(result,
                $"A valid CreateTopic should return 200; got {result.GetType().Name}.");
            Assert.AreEqual("project-x", _topicFactory.LastChannelId,
                "A non-null ChannelId must resolve the per-channel topic service via the factory.");
        }

        [TestMethod]
        public async Task CreateTopic_WithoutChannelId_UsesDefaultService_NotFactory()
        {
            var request = new CreateTopicRequest { RunId = "run-1", Name = "topic", ChannelId = null };

            await _controller.CreateTopic(request).ConfigureAwait(false);

            Assert.IsNull(_topicFactory.LastChannelId,
                "A null ChannelId must use the injected default topic service, never the factory.");
        }

        [TestMethod]
        public async Task CreateTopic_WithEmptyChannelId_UsesDefaultService_NotFactory()
        {
            var request = new CreateTopicRequest { RunId = "run-1", Name = "topic", ChannelId = string.Empty };

            await _controller.CreateTopic(request).ConfigureAwait(false);

            Assert.IsNull(_topicFactory.LastChannelId,
                "An empty ChannelId must use the injected default topic service, never the factory.");
        }

        // Records which channelId the controller resolved through the factory; the default-channel
        // (null/empty) path uses the injected topic service directly and never calls the factory.
        private sealed class StubForumTopicFactory(IForumTopicService service) : IForumTopicFactory
        {
            public string LastChannelId { get; private set; }

            public IForumTopicService Get(string channelId)
            {
                LastChannelId = channelId;
                return service;
            }
        }

        [TestMethod]
        public async Task CreateRequest_PersistsPendingRow_AndAsksChannelWithVerifiableToken()
        {
            var request = Request("Approve production deploy?");

            var result = await _facade.CreateRequest(request).ConfigureAwait(false);

            Assert.IsTrue(result.IsSuccess,
                $"CreateRequest should succeed; got IsSuccess={result.IsSuccess}.");
            Assert.AreNotEqual(Guid.Empty, result.Value.RequestId,
                "Response should carry a non-empty request id.");

            Assert.IsTrue(_host.FakeChannel.Asked.TryDequeue(out var asked),
                "The channel's ask method should have been called exactly once.");
            Assert.AreEqual(request.Question, asked.Request.Question,
                $"Channel should receive the original question; got '{asked.Request.Question}'.");

            Assert.IsTrue(_tokenService.TryVerify(asked.Token, out var tokenRequestId),
                "The correlation token passed to the channel should verify.");
            Assert.AreEqual(result.Value.RequestId, tokenRequestId,
                $"Token should resolve to the new request id; got '{tokenRequestId}'.");

            var status = await _facade.GetStatus(result.Value.RequestId).ConfigureAwait(false);
            Assert.IsTrue(status.IsSuccess, "A pending row should exist after CreateRequest.");
            Assert.AreEqual("Pending", status.Value.Status,
                $"Freshly created request should be Pending; got '{status.Value.Status}'.");
        }

        [TestMethod]
        public async Task GetAnswer_StillPending_ReturnsNoContent()
        {
            var created = await _facade.CreateRequest(Request("Wait for me?")).ConfigureAwait(false);

            var actionResult = await _controller.GetAnswer(created.Value.RequestId, wait: 0).ConfigureAwait(false);

            Assert.IsInstanceOfType<NoContentResult>(actionResult,
                $"Pending request should map to 204; got {actionResult.GetType().Name}.");
        }

        [TestMethod]
        public async Task GetAnswer_AfterCompletion_ReturnsOkWithAnswer()
        {
            var created = await _facade.CreateRequest(Request("Confirm rollout?")).ConfigureAwait(false);

            Assert.IsTrue(_host.FakeChannel.Asked.TryDequeue(out var asked),
                "Channel ask should have been recorded.");

            var applied = await _engine.CompleteAsync(asked.Token, YesNo.Confirm, CancellationToken.None)
                .ConfigureAwait(false);
            Assert.IsTrue(applied, "Driving the engine completion should apply.");

            var actionResult = await _controller.GetAnswer(created.Value.RequestId, wait: 5).ConfigureAwait(false);

            var ok = actionResult as OkObjectResult;
            Assert.IsNotNull(ok, $"Answered request should map to 200; got {actionResult.GetType().Name}.");

            var answer = ok.Value as Answer;
            Assert.IsNotNull(answer, "200 body should carry the Answer.");
            Assert.AreEqual(created.Value.RequestId, answer.RequestId,
                "Answer should carry the request id.");
            Assert.AreEqual(AnswerOutcome.Answered, answer.Outcome,
                $"Outcome should be Answered; got {answer.Outcome}.");
            Assert.AreEqual(YesNo.Confirm.Id, answer.SelectedOption.Id,
                $"Selected option should be Confirm; got '{answer.SelectedOption.Id}'.");
        }

        [TestMethod]
        public async Task Notify_CallsChannelPlainSend_WithText()
        {
            const string text = "Deployment finished.";

            var result = await _facade.Notify(new NotifyMessage { Text = text }).ConfigureAwait(false);

            Assert.IsTrue(result.IsSuccess,
                $"Notify should succeed; got IsSuccess={result.IsSuccess}.");
            Assert.IsTrue(_host.FakeChannel.Sent.TryDequeue(out var sent),
                "The channel's plain send should have been called.");
            Assert.AreEqual(text, sent.Text,
                $"Channel should receive the original text; got '{sent.Text}'.");
        }

        [TestMethod]
        public async Task CreateTopic_CreatesForumTopic_ReturnsThreadId()
        {
            var request = new CreateTopicRequest { RunId = "run-7", Name = "run-7 deploy" };

            var actionResult = await _controller.CreateTopic(request).ConfigureAwait(false);

            var ok = actionResult as OkObjectResult;
            Assert.IsNotNull(ok, $"CreateTopic should map to 200; got {actionResult.GetType().Name}.");

            var result = ok.Value as CreateTopicResult;
            Assert.IsNotNull(result, "200 body should carry the CreateTopicResult.");
            Assert.AreEqual(FakeForumTopicService.ThreadId, result.MessageThreadId,
                "Result should carry the new topic's MessageThreadId.");

            Assert.IsTrue(_host.FakeForumTopics.Created.TryDequeue(out var createdName),
                "The forum-topic service should have been asked to create a topic.");
            Assert.AreEqual("run-7 deploy", createdName, "Service should receive the request name verbatim.");
        }

        [TestMethod]
        public async Task CreateTopic_BlankName_ReturnsBadRequest()
        {
            var actionResult = await _controller.CreateTopic(new CreateTopicRequest { RunId = "run-7", Name = "  " })
                .ConfigureAwait(false);

            Assert.IsInstanceOfType<BadRequestResult>(actionResult,
                $"A blank name should map to 400; got {actionResult.GetType().Name}.");
            Assert.AreEqual(0, _host.FakeForumTopics.Created.Count,
                "A rejected request must not reach the forum-topic service.");
        }

        [TestMethod]
        public async Task CloseTopic_ClosesTheGivenThreadId_ReturnsAccepted()
        {
            var actionResult = await _controller.CloseTopic(4242, channelId: null).ConfigureAwait(false);

            Assert.IsInstanceOfType<AcceptedResult>(actionResult,
                $"CloseTopic should map to 202; got {actionResult.GetType().Name}.");
            Assert.IsTrue(_host.FakeForumTopics.Closed.TryDequeue(out var closedId),
                "The forum-topic service should have been asked to close a topic.");
            Assert.AreEqual(4242, closedId, "Service should receive the supplied thread id.");
        }

        [TestMethod]
        public async Task GetStatus_UnknownRequest_ReturnsNotFound()
        {
            var actionResult = await _controller.GetStatus(Guid.NewGuid()).ConfigureAwait(false);

            Assert.IsInstanceOfType<NotFoundObjectResult>(actionResult,
                $"Unknown request should map to 404; got {actionResult.GetType().Name}.");
        }

        private static ApprovalRequest Request(string question)
        {
            return new ApprovalRequest
            {
                Question = question,
                ChannelId = CommsTestHost.ChannelId,
                Choices = YesNo.Choices,
                Severity = Severity.Warning,
            };
        }
    }
}
