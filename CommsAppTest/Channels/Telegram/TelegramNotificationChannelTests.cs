using System.Text;
using Comms.App.Abstractions;
using Comms.App.Channels.Telegram;
using Comms.App.Data.Sent;
using Comms.App.Services;
using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Telegram.Bot.Requests;
using Telegram.Bot.Types.ReplyMarkups;

namespace Comms.Tests.Channels.Telegram
{
    [TestClass]
    public class TelegramNotificationChannelTests
    {
        private const string ChatId = "123456789";
        private const string SigningKey = "telegram-channel-test-signing-key";

        [TestMethod]
        public async Task SendAsync_Notify_SendsTextToConfiguredChatId()
        {
            // Retrieve
            var client = new FakeTelegramBotClient();
            var channel = NewChannel(client);
            var message = new NotifyMessage { Text = "deploy finished", ChannelId = "telegram" };

            // Capture
            await channel.SendAsync(message, CancellationToken.None).ConfigureAwait(false);

            // Action — the fake captured the SendMessage request
            var sent = SingleRequestOf<SendMessageRequest>(client);

            // Assert
            Assert.AreEqual("deploy finished", sent.Text, "Notify text should be forwarded verbatim.");
            Assert.AreEqual(ChatId, sent.ChatId.ToString(), "Message should target the configured ChatId.");
            Assert.IsNull(sent.ReplyMarkup, "A plain notify must not attach an inline keyboard.");
        }

        [TestMethod]
        public async Task SendAsync_WithMessageThreadId_ThreadsSendIntoThatTopic()
        {
            // Retrieve
            var client = new FakeTelegramBotClient();
            var channel = NewChannel(client);
            var message = new NotifyMessage { Text = "run update", ChannelId = "telegram", MessageThreadId = 4242 };

            // Capture
            await channel.SendAsync(message, CancellationToken.None).ConfigureAwait(false);

            // Action
            var sent = SingleRequestOf<SendMessageRequest>(client);

            // Assert
            Assert.AreEqual(4242, sent.MessageThreadId, "Send must be threaded into the supplied topic id.");
        }

        [TestMethod]
        public async Task SendAsync_WithoutMessageThreadId_SendsToGeneral()
        {
            // Retrieve
            var client = new FakeTelegramBotClient();
            var channel = NewChannel(client);
            var message = new NotifyMessage { Text = "run update", ChannelId = "telegram" };

            // Capture
            await channel.SendAsync(message, CancellationToken.None).ConfigureAwait(false);

            // Action
            var sent = SingleRequestOf<SendMessageRequest>(client);

            // Assert
            Assert.IsNull(sent.MessageThreadId, "A null thread id must leave the send on the group root (General).");
        }

        [TestMethod]
        public async Task AskAsync_SendsInlineKeyboard_WithCallbackDataPerChoice()
        {
            // Retrieve
            var client = new FakeTelegramBotClient();
            var channel = NewChannel(client);
            var tokenService = NewTokenService();
            var request = new ApprovalRequest
            {
                Question = "Approve deploy?",
                ChannelId = "telegram",
                PolicyName = null,
                Choices = YesNo.Choices,
            };
            var token = tokenService.Mint(request.RequestId);

            // Capture
            await channel.AskAsync(request, token, CancellationToken.None).ConfigureAwait(false);

            // Action
            var sent = SingleRequestOf<SendMessageRequest>(client);
            var keyboard = sent.ReplyMarkup as InlineKeyboardMarkup;
            var buttons = keyboard.InlineKeyboard.SelectMany(row => row).ToList();

            // Assert
            Assert.AreEqual("\U0001F7E2 Approve deploy?", sent.Text, "Question text should be sent with the tier marker prefix (Info -> green).");
            Assert.AreEqual(ChatId, sent.ChatId.ToString(), "Ask should target the configured ChatId.");
            Assert.AreEqual(2, buttons.Count, "A yes/no request should render two buttons.");

            foreach (var button in buttons)
            {
                var byteCount = Encoding.UTF8.GetByteCount(button.CallbackData);
                Assert.IsTrue(byteCount <= 64, $"callback_data was {byteCount} bytes; Telegram limit is 64.");

                var parts = button.CallbackData.Split(':');
                Assert.AreEqual(2, parts.Length, "callback_data must be 'action:token'.");
                Assert.AreEqual(1, parts[0].Length, "Action segment must be a single char to preserve the token budget.");

                Assert.IsTrue(tokenService.TryVerify(parts[1], out var roundTripped),
                    "The token segment must verify against the real token service.");
                Assert.AreEqual(request.RequestId, roundTripped,
                    $"Token should round-trip to the request id; got {roundTripped}.");
            }

            var confirm = buttons.Single(b => b.CallbackData.StartsWith("c:", StringComparison.Ordinal));
            var deny = buttons.Single(b => b.CallbackData.StartsWith("d:", StringComparison.Ordinal));
            Assert.AreEqual(YesNo.Confirm.Label, confirm.Text, "Confirm button label should match the option.");
            Assert.AreEqual(YesNo.Deny.Label, deny.Text, "Deny button label should match the option.");
        }

        [TestMethod]
        public void ComposeAskText_CriticalWithIdentity_PrependsRedMarkerAndAgentToolHeader()
        {
            var request = new ApprovalRequest
            {
                Question = "rm -rf /x",
                Choices = YesNo.Choices,
                Severity = Severity.Critical,
                AgentId = "aqueen",
                Tool = "EditFile",
            };

            Assert.AreEqual("\U0001F534 [aqueen/EditFile]\nrm -rf /x",
                TelegramNotificationChannel.ComposeAskText(request));
        }

        [TestMethod]
        public void ComposeAskText_InfoNoIdentity_PrependsGreenMarkerOnly()
        {
            var request = new ApprovalRequest { Question = "proceed?", Choices = YesNo.Choices };

            Assert.AreEqual("\U0001F7E2 proceed?", TelegramNotificationChannel.ComposeAskText(request));
        }

        [TestMethod]
        public void ComposeAskText_WarningAgentOnly_PrependsYellowMarkerAndAgentHeader()
        {
            var request = new ApprovalRequest
            {
                Question = "deploy?",
                Choices = YesNo.Choices,
                Severity = Severity.Warning,
                AgentId = "claude-hook",
            };

            Assert.AreEqual("\U0001F7E1 [claude-hook]\ndeploy?",
                TelegramNotificationChannel.ComposeAskText(request));
        }

        private static TelegramNotificationChannel NewChannel(FakeTelegramBotClient client) =>
            new(
                client,
                new TelegramChannelOptions("telegram", "bot-token", ChatId),
                new InMemorySentMessageStore(TimeProvider.System),
                NullLogger<TelegramNotificationChannel>.Instance);

        private static ICorrelationTokenService NewTokenService() =>
            new CorrelationTokenService(Options.Create(new CommsSettings
            {
                DefaultChannel = "telegram",
                SigningKey = SigningKey,
            }));

        private static T SingleRequestOf<T>(FakeTelegramBotClient client)
        {
            var matching = client.Requests.OfType<T>().ToList();
            Assert.AreEqual(1, matching.Count, $"Expected exactly one {typeof(T).Name}; got {matching.Count}.");
            return matching[0];
        }
    }
}
