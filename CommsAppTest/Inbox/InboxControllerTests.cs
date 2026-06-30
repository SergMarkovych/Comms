using System.Security.Claims;
using Comms.App.Abstractions;
using Comms.App.Controllers;
using Comms.App.Data.Inbox;
using Comms.App.Services;
using Comms.Dto;
using Comms.Models;
using Comms.Tests.Store;
using Comms.Tests.TestSupport;
using Microsoft.AspNetCore.Http;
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

            // Default to the admin identity ("*" channel), mirroring a single-admin-key deployment that
            // reaches every channel — the back-compat path the legacy poll tests below exercise.
            _controller = NewController(TestPrincipals.Admin());
        }

        private InboxController NewController(ClaimsPrincipal user)
        {
            return new InboxController(_store, new ChannelAccessAuthorizer())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = user },
                },
            };
        }

        [TestMethod]
        public async Task Poll_AllChannels_AsAdmin_IsAllowed()
        {
            // AB#718: the all-channels poll is now admin-governed (it evicts across every channel), which
            // subsumes the former S1 channel-count guard. The admin key reaches it regardless of how many
            // channels exist, so the legacy all-channels consumer (single admin key) is unaffected.
            var result = await _controller.Poll(after: null, wait: 0, channelId: null, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsInstanceOfType<NoContentResult>(result,
                $"The admin identity must be allowed the all-channels poll (empty inbox -> 204); got {result.GetType().Name}.");
        }

        [TestMethod]
        public async Task Poll_AllChannels_WithChannelKey_Forbidden403()
        {
            var controller = NewController(TestPrincipals.ForChannel("cha"));

            var result = await controller.Poll(after: null, wait: 0, channelId: null, CancellationToken.None)
                .ConfigureAwait(false);

            var status = result as StatusCodeResult;
            Assert.IsNotNull(status, $"A per-channel key's all-channels poll must be forbidden; got {result.GetType().Name}.");
            Assert.AreEqual(StatusCodes.Status403Forbidden, status.StatusCode,
                "A per-channel key may never run the admin-only all-channels poll.");
        }

        [TestMethod]
        public async Task Poll_ForeignChannel_WithChannelKey_Forbidden403()
        {
            var controller = NewController(TestPrincipals.ForChannel("cha"));

            var result = await controller.Poll(after: null, wait: 0, channelId: "chb", CancellationToken.None)
                .ConfigureAwait(false);

            var status = result as StatusCodeResult;
            Assert.IsNotNull(status, $"Polling a foreign channel must be forbidden; got {result.GetType().Name}.");
            Assert.AreEqual(StatusCodes.Status403Forbidden, status.StatusCode,
                "A per-channel key polling another channel must be 403.");
        }

        [TestMethod]
        public async Task Poll_OwnChannel_WithChannelKey_IsAllowed()
        {
            var controller = NewController(TestPrincipals.ForChannel("cha"));

            var result = await controller.Poll(after: null, wait: 0, channelId: "cha", CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsInstanceOfType<NoContentResult>(result,
                $"A per-channel key polling its OWN channel must be allowed (empty inbox -> 204); got {result.GetType().Name}.");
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
