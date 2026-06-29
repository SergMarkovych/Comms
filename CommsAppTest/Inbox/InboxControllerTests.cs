using Comms.App.Abstractions;
using Comms.App.Controllers;
using Comms.App.Data.Inbox;
using Comms.Dto;
using Comms.Models;
using Comms.Tests.Store;
using Comms.Types.Configurations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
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
            _controller = NewController(channelCount: 1);
        }

        private InboxController NewController(int channelCount)
        {
            var channels = new Dictionary<string, ChannelSettings>();
            for (var i = 0; i < channelCount; i++)
            {
                channels["ch" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)] = new ChannelSettings();
            }

            return new InboxController(_store, Options.Create(new CommsSettings { Channels = channels }));
        }

        [TestMethod]
        public async Task Poll_AllChannels_WithMultipleChannels_Rejected400()
        {
            var controller = NewController(channelCount: 2);

            var result = await controller.Poll(after: null, wait: 0, channelId: null, CancellationToken.None)
                .ConfigureAwait(false);

            var problem = result as ObjectResult;
            Assert.IsNotNull(problem, $"An all-channels poll with >1 channel must be rejected; got {result.GetType().Name}.");
            Assert.AreEqual(400, problem.StatusCode,
                "An all-channels poll must be 400 with multiple channels (S1: prevents cross-channel eviction).");
        }

        [TestMethod]
        public async Task Poll_AllChannels_WithSingleChannel_IsAllowed()
        {
            var controller = NewController(channelCount: 1);

            var result = await controller.Poll(after: null, wait: 0, channelId: null, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsInstanceOfType<NoContentResult>(result,
                $"A single-channel deployment keeps the legacy all-channels poll (empty inbox -> 204); got {result.GetType().Name}.");
        }

        [TestMethod]
        public async Task EnqueuedMessage_IsDeliveredByPoll_With200AndBody()
        {
            // Retrieve: enqueue in-process via the store — the only inbound producer in production is
            // the owner-ChatId-gated Telegram receiver (there is no HTTP enqueue action; AB#452).
            var message = new InboundMessage { RunId = "run-1", Kind = InboundKind.Goal, Text = "go" };

            // Capture
            await _store.EnqueueAsync(message, CancellationToken.None).ConfigureAwait(false);

            // Action
            var polled = await _controller.Poll(after: null, wait: 0, channelId: null, CancellationToken.None)
                .ConfigureAwait(false);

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
            var polled = await _controller.Poll(after: null, wait: 0, channelId: null, CancellationToken.None)
                .ConfigureAwait(false);

            // Assert
            Assert.IsInstanceOfType<NoContentResult>(polled,
                $"Empty inbox poll should map to 204; got {polled.GetType().Name}.");
        }

        [TestMethod]
        public async Task Poll_AfterCursor_DeliversOnlyNewerThenNoContent()
        {
            // Capture: enqueue + first drain to obtain a cursor
            await _store.EnqueueAsync(
                new InboundMessage { RunId = "r", Kind = InboundKind.Goal, Text = "first" },
                CancellationToken.None).ConfigureAwait(false);

            var first = await _controller.Poll(after: null, wait: 0, channelId: null, CancellationToken.None).ConfigureAwait(false);
            var firstBody = (first as OkObjectResult).Value as InboxPollResult;

            // Action: re-poll from the cursor with nothing newer
            var second = await _controller.Poll(after: firstBody.NextCursor, wait: 0, channelId: null, CancellationToken.None)
                .ConfigureAwait(false);

            // Assert: the second poll sees nothing new -> 204
            Assert.IsInstanceOfType<NoContentResult>(second,
                $"Re-polling a drained cursor should return 204; got {second.GetType().Name}.");
        }
    }
}
