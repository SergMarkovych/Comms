using Comms.App.Abstractions;
using Comms.App.Channels.Telegram;
using Comms.App.Services;
using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;

namespace Comms.Tests.Channels.Telegram
{
    [TestClass]
    public class TelegramInboundReceiverTests
    {
        private const string SigningKey = "telegram-inbound-test-signing-key";

        [TestMethod]
        public async Task HandleUpdate_ConfirmCallback_CompletesWithConfirm_AndAnswersCallback()
        {
            // Retrieve
            var client = new FakeTelegramBotClient();
            var engine = new FakeApprovalEngine();
            var tokenService = NewTokenService();
            var receiver = NewReceiver(engine, tokenService);

            var requestId = Guid.NewGuid();
            var token = tokenService.Mint(requestId);
            var update = CallbackUpdate("cb-1", TelegramCallbackData.Encode(YesNo.Confirm, token));

            // Capture
            await receiver.HandleUpdateAsync(client, update, CancellationToken.None).ConfigureAwait(false);

            // Action / Assert
            Assert.AreEqual(1, engine.CompleteCallCount, "Confirm callback should drive exactly one completion.");
            Assert.AreEqual(token, engine.LastToken, "Completion should use the verified correlation token.");
            Assert.AreEqual(YesNo.Confirm.Id, engine.LastOption.Id, "Confirm action should map to the Confirm option.");

            var answer = SingleRequestOf<AnswerCallbackQueryRequest>(client);
            Assert.AreEqual("cb-1", answer.CallbackQueryId, "The originating callback query must be answered to stop the spinner.");
        }

        [TestMethod]
        public async Task HandleUpdate_DenyCallback_CompletesWithDeny_AndAnswersCallback()
        {
            var client = new FakeTelegramBotClient();
            var engine = new FakeApprovalEngine();
            var tokenService = NewTokenService();
            var receiver = NewReceiver(engine, tokenService);

            var token = tokenService.Mint(Guid.NewGuid());
            var update = CallbackUpdate("cb-2", TelegramCallbackData.Encode(YesNo.Deny, token));

            await receiver.HandleUpdateAsync(client, update, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, engine.CompleteCallCount, "Deny callback should drive exactly one completion.");
            Assert.AreEqual(YesNo.Deny.Id, engine.LastOption.Id, "Deny action should map to the Deny option.");

            var answer = SingleRequestOf<AnswerCallbackQueryRequest>(client);
            Assert.AreEqual("cb-2", answer.CallbackQueryId, "Deny callback must also be answered.");
        }

        [TestMethod]
        public async Task HandleUpdate_GarbageCallbackData_DoesNotComplete_ButStillAnswersCallback()
        {
            var client = new FakeTelegramBotClient();
            var engine = new FakeApprovalEngine();
            var receiver = NewReceiver(engine, NewTokenService());

            var update = CallbackUpdate("cb-3", "not-a-valid-payload");

            await receiver.HandleUpdateAsync(client, update, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(0, engine.CompleteCallCount, "Unparseable callback_data must not resume any request.");

            var answer = SingleRequestOf<AnswerCallbackQueryRequest>(client);
            Assert.AreEqual("cb-3", answer.CallbackQueryId, "Even a discarded callback must be answered so the button stops spinning.");
        }

        [TestMethod]
        public async Task HandleUpdate_TamperedToken_DoesNotComplete_ButStillAnswersCallback()
        {
            var client = new FakeTelegramBotClient();
            var engine = new FakeApprovalEngine();
            var tokenService = NewTokenService();
            var receiver = NewReceiver(engine, tokenService);

            var token = tokenService.Mint(Guid.NewGuid());
            var tampered = (token[0] == 'A' ? 'B' : 'A') + token[1..];
            var update = CallbackUpdate("cb-4", TelegramCallbackData.ConfirmAction + ":" + tampered);

            await receiver.HandleUpdateAsync(client, update, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(0, engine.CompleteCallCount, "A tampered token must be rejected before any completion.");

            var answer = SingleRequestOf<AnswerCallbackQueryRequest>(client);
            Assert.AreEqual("cb-4", answer.CallbackQueryId, "A rejected-token callback must still be answered.");
        }

        private static TelegramInboundReceiver NewReceiver(
            FakeApprovalEngine engine, ICorrelationTokenService tokenService) =>
            new(
                new FakeTelegramBotClient(),
                engine,
                tokenService,
                NullLogger<TelegramInboundReceiver>.Instance);

        private static ICorrelationTokenService NewTokenService() =>
            new CorrelationTokenService(Options.Create(new CommsSettings
            {
                DefaultChannel = "telegram",
                SigningKey = SigningKey,
            }));

        private static Update CallbackUpdate(string callbackQueryId, string callbackData) =>
            new()
            {
                CallbackQuery = new CallbackQuery
                {
                    Id = callbackQueryId,
                    Data = callbackData,
                },
            };

        private static T SingleRequestOf<T>(FakeTelegramBotClient client)
        {
            var matching = client.Requests.OfType<T>().ToList();
            Assert.AreEqual(1, matching.Count, $"Expected exactly one {typeof(T).Name}; got {matching.Count}.");
            return matching[0];
        }
    }
}
