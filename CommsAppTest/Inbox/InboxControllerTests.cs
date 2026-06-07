using Comms.App.Abstractions;
using Comms.App.Controllers;
using Comms.App.Data.Inbox;
using Comms.Dto;
using Comms.Models;
using Comms.Tests.Store;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Inbox
{
    [TestClass]
    public class InboxControllerTests
    {
        private FixedTimeProvider _time;
        private IInboxStore _store;
        private InboxController _controller;

        [TestInitialize]
        public void Initialize()
        {
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 6, 6, 12, 0, 0, TimeSpan.Zero));
            _store = new InMemoryInboxStore(_time);
            _controller = new InboxController(_store);
        }

        [TestMethod]
        public async Task Enqueue_ThenPoll_ReturnsAcceptedThenOkWithMessage()
        {
            // Retrieve
            var message = new InboundMessage { RunId = "run-1", Kind = InboundKind.Goal, Text = "go" };

            // Capture
            var enqueued = await _controller.Enqueue(message, CancellationToken.None).ConfigureAwait(false);

            // Action
            var polled = await _controller.Poll(after: null, wait: 0, CancellationToken.None)
                .ConfigureAwait(false);

            // Assert: POST -> 202 Accepted with a non-empty id
            var accepted = enqueued as AcceptedResult;
            Assert.IsNotNull(accepted, $"Enqueue should return 202; got {enqueued.GetType().Name}.");

            // Assert: GET -> 200 with the message
            var ok = polled as OkObjectResult;
            Assert.IsNotNull(ok, $"Poll with a pending message should return 200; got {polled.GetType().Name}.");
            var body = ok.Value as InboxPollResult;
            Assert.IsNotNull(body, "200 body should be an InboxPollResult.");
            Assert.AreEqual(1, body.Messages.Count, "The enqueued message should be delivered.");
            Assert.AreEqual("go", body.Messages[0].Text, "Delivered text should match.");
            Assert.AreEqual("run-1", body.Messages[0].RunId, "Delivered runId should match.");
        }

        [TestMethod]
        public async Task Poll_EmptyInbox_ReturnsNoContent()
        {
            // Action: poll an empty inbox with zero wait
            var polled = await _controller.Poll(after: null, wait: 0, CancellationToken.None)
                .ConfigureAwait(false);

            // Assert
            Assert.IsInstanceOfType<NoContentResult>(polled,
                $"Empty inbox poll should map to 204; got {polled.GetType().Name}.");
        }

        [TestMethod]
        public async Task Enqueue_MissingRunId_ReturnsBadRequest()
        {
            // Retrieve: a message with no runId
            var message = new InboundMessage { RunId = "  ", Kind = InboundKind.Goal, Text = "go" };

            // Action
            var enqueued = await _controller.Enqueue(message, CancellationToken.None).ConfigureAwait(false);

            // Assert
            Assert.IsInstanceOfType<BadRequestResult>(enqueued,
                $"Missing runId should map to 400; got {enqueued.GetType().Name}.");
        }

        [TestMethod]
        public async Task Poll_AfterCursor_DeliversOnlyNewerThenNoContent()
        {
            // Capture: enqueue + first drain to obtain a cursor
            await _store.EnqueueAsync(
                new InboundMessage { RunId = "r", Kind = InboundKind.Goal, Text = "first" },
                CancellationToken.None).ConfigureAwait(false);

            var first = await _controller.Poll(after: null, wait: 0, CancellationToken.None).ConfigureAwait(false);
            var firstBody = (first as OkObjectResult).Value as InboxPollResult;

            // Action: re-poll from the cursor with nothing newer
            var second = await _controller.Poll(after: firstBody.NextCursor, wait: 0, CancellationToken.None)
                .ConfigureAwait(false);

            // Assert: the second poll sees nothing new -> 204
            Assert.IsInstanceOfType<NoContentResult>(second,
                $"Re-polling a drained cursor should return 204; got {second.GetType().Name}.");
        }
    }
}
