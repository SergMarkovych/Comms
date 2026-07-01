using System.Security.Claims;
using Comms.App.Abstractions;
using Comms.App.Controllers;
using Comms.App.Data.Sent;
using Comms.App.Services;
using Comms.Models;
using Comms.Tests.Store;
using Comms.Tests.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Sent
{
    [TestClass]
    public class SentControllerTests
    {
        private FixedTimeProvider _time;
        private ISentMessageStore _store;
        private SentController _controller;

        [TestInitialize]
        public async Task Initialize()
        {
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 6, 30, 12, 0, 0, TimeSpan.Zero));
            _store = new InMemorySentMessageStore(_time);

            await _store.RecordAsync(Sent(1, 100, "cha", "for cha"), CancellationToken.None).ConfigureAwait(false);
            await _store.RecordAsync(Sent(2, 200, "chb", "for chb"), CancellationToken.None).ConfigureAwait(false);

            _controller = NewController(TestPrincipals.Admin());
        }

        private SentController NewController(ClaimsPrincipal user) =>
            new(_store, new ChannelAccessAuthorizer())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = user },
                },
            };

        private static SentMessage Sent(long messageId, long chatId, string channelId, string text) =>
            new()
            {
                MessageId = messageId,
                ChatId = chatId,
                ChannelId = channelId,
                Text = text,
            };

        [TestMethod]
        public async Task List_AllChannels_AsAdmin_ReturnsEveryChannel()
        {
            var result = await _controller.List(channelId: null, take: null, CancellationToken.None).ConfigureAwait(false);

            var ok = result as OkObjectResult;
            Assert.IsNotNull(ok, $"Admin's all-channels read should return 200; got {result.GetType().Name}.");
            var body = ok.Value as IReadOnlyList<SentMessage>;
            Assert.IsNotNull(body, "200 body should be the sent-message list.");
            Assert.AreEqual(2, body.Count, "Admin must see every channel's sent rows.");
        }

        [TestMethod]
        public async Task List_OwnChannel_WithChannelKey_ReturnsOnlyOwnRows()
        {
            var controller = NewController(TestPrincipals.ForChannel("cha"));

            var result = await controller.List(channelId: "cha", take: null, CancellationToken.None).ConfigureAwait(false);

            var ok = result as OkObjectResult;
            Assert.IsNotNull(ok, $"A per-channel key reading its own channel should return 200; got {result.GetType().Name}.");
            var body = ok.Value as IReadOnlyList<SentMessage>;
            Assert.IsNotNull(body, "200 body should be the sent-message list.");
            Assert.AreEqual(1, body.Count, "A per-channel key must see only its own channel's rows.");
            Assert.AreEqual("for cha", body[0].Text, "The returned row must belong to the caller's channel.");
        }

        [TestMethod]
        public async Task List_ForeignChannel_WithChannelKey_Forbidden403()
        {
            var controller = NewController(TestPrincipals.ForChannel("cha"));

            var result = await controller.List(channelId: "chb", take: null, CancellationToken.None).ConfigureAwait(false);

            var status = result as StatusCodeResult;
            Assert.IsNotNull(status, $"Reading a foreign channel must be forbidden; got {result.GetType().Name}.");
            Assert.AreEqual(StatusCodes.Status403Forbidden, status.StatusCode,
                "A per-channel key reading another channel must be 403.");
        }

        [TestMethod]
        public async Task List_AllChannels_WithChannelKey_Forbidden403()
        {
            var controller = NewController(TestPrincipals.ForChannel("cha"));

            var result = await controller.List(channelId: null, take: null, CancellationToken.None).ConfigureAwait(false);

            var status = result as StatusCodeResult;
            Assert.IsNotNull(status, $"A per-channel key's all-channels read must be forbidden; got {result.GetType().Name}.");
            Assert.AreEqual(StatusCodes.Status403Forbidden, status.StatusCode,
                "A per-channel key may never run the admin-only all-channels read.");
        }

        [TestMethod]
        public async Task List_EmptyChannelId_NormalizesToAllChannels()
        {
            var result = await _controller.List(channelId: string.Empty, take: null, CancellationToken.None).ConfigureAwait(false);

            var ok = result as OkObjectResult;
            Assert.IsNotNull(ok, $"An empty channelId must normalize to the all-channels read; got {result.GetType().Name}.");
            var body = ok.Value as IReadOnlyList<SentMessage>;
            Assert.IsNotNull(body, "200 body should be the sent-message list.");
            Assert.AreEqual(2, body.Count, "Empty channelId => null => all channels for the admin caller.");
        }

        [TestMethod]
        public async Task List_Unauthenticated_Forbidden403()
        {
            var controller = NewController(TestPrincipals.None());

            var result = await controller.List(channelId: "cha", take: null, CancellationToken.None).ConfigureAwait(false);

            var status = result as StatusCodeResult;
            Assert.IsNotNull(status, $"An unauthenticated caller must be forbidden; got {result.GetType().Name}.");
            Assert.AreEqual(StatusCodes.Status403Forbidden, status.StatusCode,
                "The authorizer fails closed for an unauthenticated identity.");
        }
    }
}
