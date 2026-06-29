using System.Globalization;
using Comms.App.Abstractions;
using Comms.App.Channels.Telegram;
using Comms.App.Data.Inbox;
using Comms.App.Services;
using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Telegram.Bot.Types;

namespace Comms.Tests.Channels.Telegram
{
    // AB#364: the owner's Telegram MESSAGES (not just button taps) become inbox entries (ADR-0007).
    // These tests drive the REAL TelegramUpdateProcessor + the REAL InMemoryInboxStore (no mocks);
    // ChatId-only authz is the load-bearing control and is asserted at the message level.
    [TestClass]
    public class TelegramInboundMessageTests
    {
        private const string SigningKey = "telegram-inbound-message-test-signing-key";
        private const string OwnerChatId = "424242";

        [TestMethod]
        public async Task OwnerGoalMessage_EnqueuesGoal_WithVerbStrippedText()
        {
            // Retrieve
            var inbox = NewInbox();
            var processor = NewProcessor(inbox);
            var update = MessageUpdate(chatId: 424242, text: "/goal ship the release", threadId: null);

            // Capture
            await processor.ProcessUpdateAsync(update, new FakeTelegramBotClient(), OwnerChatId, "test-channel", CancellationToken.None)
                .ConfigureAwait(false);
            var enqueued = await DrainAsync(inbox).ConfigureAwait(false);

            // Action / Assert
            Assert.AreEqual(1, enqueued.Count, "An owner /goal must enqueue exactly one inbound message.");
            Assert.AreEqual(InboundKind.Goal, enqueued[0].Kind, "A /goal verb must map to InboundKind.Goal.");
            Assert.AreEqual("ship the release", enqueued[0].Text, "Text must be the payload after the verb, verb stripped.");
        }

        [TestMethod]
        public async Task OwnerMessage_StampsChannelId_OnEnqueuedInbound()
        {
            var inbox = NewInbox();
            var processor = NewProcessor(inbox);
            var update = MessageUpdate(chatId: 424242, text: "/goal ship project A", threadId: null);

            await processor.ProcessUpdateAsync(update, new FakeTelegramBotClient(), OwnerChatId, "project-a", CancellationToken.None)
                .ConfigureAwait(false);
            var enqueued = await DrainAsync(inbox).ConfigureAwait(false);

            Assert.AreEqual(1, enqueued.Count, "An owner message must enqueue exactly one inbound.");
            Assert.AreEqual("project-a", enqueued[0].ChannelId,
                "The processor must stamp the channel the message arrived on so consumers can poll per channel.");
        }

        [TestMethod]
        public async Task NonOwnerMessage_IsRejected_InboxStaysEmpty()
        {
            var inbox = NewInbox();
            var processor = NewProcessor(inbox);
            // A valid /goal verb, but from a DIFFERENT chat id than the configured owner.
            var update = MessageUpdate(chatId: 999999, text: "/goal exfiltrate secrets", threadId: null);

            await processor.ProcessUpdateAsync(update, new FakeTelegramBotClient(), OwnerChatId, "test-channel", CancellationToken.None)
                .ConfigureAwait(false);
            var enqueued = await DrainAsync(inbox).ConfigureAwait(false);

            Assert.AreEqual(0, enqueued.Count,
                "A message from a non-owner chat id must be rejected outright — never enqueued, regardless of its text.");
        }

        [TestMethod]
        public async Task OwnerControlStop_EnqueuesControl_WithNormalizedSubCommand()
        {
            var inbox = NewInbox();
            var processor = NewProcessor(inbox);
            var update = MessageUpdate(chatId: 424242, text: "/control STOP", threadId: 77);

            await processor.ProcessUpdateAsync(update, new FakeTelegramBotClient(), OwnerChatId, "test-channel", CancellationToken.None)
                .ConfigureAwait(false);
            var enqueued = await DrainAsync(inbox).ConfigureAwait(false);

            Assert.AreEqual(1, enqueued.Count, "An owner /control stop must enqueue exactly one message.");
            Assert.AreEqual(InboundKind.Control, enqueued[0].Kind, "A /control verb must map to InboundKind.Control.");
            Assert.AreEqual("stop", enqueued[0].Text, "The control sub-command must be lower-cased and verb-stripped.");
        }

        [TestMethod]
        public async Task MessageThreadId_MapsToRunId()
        {
            var inbox = NewInbox();
            var processor = NewProcessor(inbox);
            var update = MessageUpdate(chatId: 424242, text: "/answer yes", threadId: 12345);

            await processor.ProcessUpdateAsync(update, new FakeTelegramBotClient(), OwnerChatId, "test-channel", CancellationToken.None)
                .ConfigureAwait(false);
            var enqueued = await DrainAsync(inbox).ConfigureAwait(false);

            Assert.AreEqual(1, enqueued.Count, "An owner /answer must enqueue exactly one message.");
            Assert.AreEqual(InboundKind.Answer, enqueued[0].Kind, "An /answer verb must map to InboundKind.Answer.");
            Assert.AreEqual("12345", enqueued[0].RunId,
                "The forum topic message_thread_id must address the run via RunId.");
        }

        [TestMethod]
        public async Task OwnerMessageWithThread_PopulatesMessageThreadId()
        {
            // Retrieve
            var inbox = NewInbox();
            var processor = NewProcessor(inbox);
            var update = MessageUpdate(chatId: 424242, text: "/answer yes", threadId: 12345);

            // Capture
            await processor.ProcessUpdateAsync(update, new FakeTelegramBotClient(), OwnerChatId, "test-channel", CancellationToken.None)
                .ConfigureAwait(false);
            var enqueued = await DrainAsync(inbox).ConfigureAwait(false);

            // Action / Assert
            Assert.AreEqual(1, enqueued.Count, "An owner /answer must enqueue exactly one message.");
            Assert.AreEqual(12345, enqueued[0].MessageThreadId,
                "The Telegram message_thread_id must flow through explicitly as MessageThreadId.");
        }

        [TestMethod]
        public async Task OwnerMessageWithNoThread_LeavesMessageThreadIdNull()
        {
            // Retrieve
            var inbox = NewInbox();
            var processor = NewProcessor(inbox);
            var update = MessageUpdate(chatId: 424242, text: "/goal start fresh", threadId: null);

            // Capture
            await processor.ProcessUpdateAsync(update, new FakeTelegramBotClient(), OwnerChatId, "test-channel", CancellationToken.None)
                .ConfigureAwait(false);
            var enqueued = await DrainAsync(inbox).ConfigureAwait(false);

            // Action / Assert
            Assert.AreEqual(1, enqueued.Count, "A new-run /goal must still enqueue.");
            Assert.IsNull(enqueued[0].MessageThreadId,
                "A message with no forum topic must leave MessageThreadId null.");
        }

        [TestMethod]
        public async Task GoalWithNoThread_MintsNonEmptyRunId()
        {
            var inbox = NewInbox();
            var processor = NewProcessor(inbox);
            var update = MessageUpdate(chatId: 424242, text: "/goal start fresh", threadId: null);

            await processor.ProcessUpdateAsync(update, new FakeTelegramBotClient(), OwnerChatId, "test-channel", CancellationToken.None)
                .ConfigureAwait(false);
            var enqueued = await DrainAsync(inbox).ConfigureAwait(false);

            Assert.AreEqual(1, enqueued.Count, "A new-run /goal must still enqueue.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(enqueued[0].RunId),
                "A /goal with no forum topic must mint a fresh, non-empty run id.");
        }

        [TestMethod]
        public async Task UnknownVerb_IsNotEnqueued()
        {
            var inbox = NewInbox();
            var processor = NewProcessor(inbox);
            var update = MessageUpdate(chatId: 424242, text: "/launch the missiles", threadId: null);

            await processor.ProcessUpdateAsync(update, new FakeTelegramBotClient(), OwnerChatId, "test-channel", CancellationToken.None)
                .ConfigureAwait(false);
            var enqueued = await DrainAsync(inbox).ConfigureAwait(false);

            Assert.AreEqual(0, enqueued.Count, "A message with no recognized verb must be ignored, never enqueued.");
        }

        private static InMemoryInboxStore NewInbox() => new(TimeProvider.System);

        private static TelegramUpdateProcessor NewProcessor(IInboxStore inbox) =>
            new(
                new FakeApprovalEngine(),
                NewTokenService(),
                inbox,
                NullLogger<TelegramUpdateProcessor>.Instance);

        private static ICorrelationTokenService NewTokenService() =>
            new CorrelationTokenService(Options.Create(new CommsSettings
            {
                DefaultChannel = "telegram",
                SigningKey = SigningKey,
            }));

        private static Update MessageUpdate(long chatId, string text, int? threadId) =>
            new()
            {
                Message = new Message
                {
                    Chat = new Chat { Id = chatId },
                    Text = text,
                    MessageThreadId = threadId,
                },
            };

        // Reads everything currently enqueued; a zero wait means "what's there now", which is enough
        // because the processor enqueues synchronously before ProcessUpdateAsync returns.
        private static async Task<IReadOnlyList<InboundMessage>> DrainAsync(IInboxStore inbox)
        {
            var result = await inbox
                .PollAsync(afterCursor: "0", maxWait: TimeSpan.Zero, CancellationToken.None)
                .ConfigureAwait(false);
            return result.Messages;
        }
    }
}
