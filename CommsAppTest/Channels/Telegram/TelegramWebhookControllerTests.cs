using System.Text;
using Comms.App.Abstractions;
using Comms.App.Channels.Telegram;
using Comms.App.Controllers;
using Comms.App.Data.Inbox;
using Comms.App.Services;
using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;

namespace Comms.Tests.Channels.Telegram
{
    [TestClass]
    public class TelegramWebhookControllerTests
    {
        private const string ChannelId = "telegram";
        private const string SecretToken = "s3cr3t-webhook-token";
        private const string SigningKey = "telegram-webhook-test-signing-key";
        private const string SecretTokenHeader = "X-Telegram-Bot-Api-Secret-Token";

        [TestMethod]
        public async Task Receive_ForgedSecretToken_Returns401_AndDoesNotComplete()
        {
            var engine = new FakeApprovalEngine();
            var tokenService = NewTokenService();
            var controller = NewController(engine, tokenService, out _);

            var token = tokenService.Mint(Guid.NewGuid());
            var body = CallbackUpdateJson("cb-1", TelegramCallbackData.Encode(YesNo.Confirm, token));
            SetRequest(controller, body, presentedSecret: "wrong-token");

            var result = await controller.Receive(ChannelId, CancellationToken.None).ConfigureAwait(false);

            Assert.IsInstanceOfType<UnauthorizedResult>(result, "A forged secret token must be rejected with 401.");
            Assert.AreEqual(0, engine.CompleteCallCount, "A forged secret token must not reach the engine.");
        }

        [TestMethod]
        public async Task Receive_MissingSecretToken_Returns401_AndDoesNotComplete()
        {
            var engine = new FakeApprovalEngine();
            var tokenService = NewTokenService();
            var controller = NewController(engine, tokenService, out _);

            var token = tokenService.Mint(Guid.NewGuid());
            var body = CallbackUpdateJson("cb-2", TelegramCallbackData.Encode(YesNo.Confirm, token));
            SetRequest(controller, body, presentedSecret: null);

            var result = await controller.Receive(ChannelId, CancellationToken.None).ConfigureAwait(false);

            Assert.IsInstanceOfType<UnauthorizedResult>(result, "A missing secret token must be rejected with 401.");
            Assert.AreEqual(0, engine.CompleteCallCount, "A missing secret token must not reach the engine.");
        }

        [TestMethod]
        public async Task Receive_UnknownChannel_Returns401_AndDoesNotComplete()
        {
            var engine = new FakeApprovalEngine();
            var tokenService = NewTokenService();
            var controller = NewController(engine, tokenService, out _);

            var token = tokenService.Mint(Guid.NewGuid());
            var body = CallbackUpdateJson("cb-3", TelegramCallbackData.Encode(YesNo.Confirm, token));
            SetRequest(controller, body, presentedSecret: SecretToken);

            var result = await controller.Receive("does-not-exist", CancellationToken.None).ConfigureAwait(false);

            Assert.IsInstanceOfType<UnauthorizedResult>(result, "An unknown channel id must be rejected with 401.");
            Assert.AreEqual(0, engine.CompleteCallCount, "An unknown channel must not reach the engine.");
        }

        [TestMethod]
        public async Task Receive_ValidSecret_ValidCallback_CompletesWithConfirm_AndAnswersCallback()
        {
            var engine = new FakeApprovalEngine();
            var tokenService = NewTokenService();
            var controller = NewController(engine, tokenService, out var client);

            var token = tokenService.Mint(Guid.NewGuid());
            var body = CallbackUpdateJson("cb-4", TelegramCallbackData.Encode(YesNo.Confirm, token));
            SetRequest(controller, body, presentedSecret: SecretToken);

            var result = await controller.Receive(ChannelId, CancellationToken.None).ConfigureAwait(false);

            Assert.IsInstanceOfType<OkResult>(result, "A valid secret + valid callback must return 200.");
            Assert.AreEqual(1, engine.CompleteCallCount, "A valid callback must drive exactly one completion.");
            Assert.AreEqual(token, engine.LastToken, "Completion must use the verified correlation token.");
            Assert.AreEqual(YesNo.Confirm.Id, engine.LastOption.Id, "Confirm action must map to the Confirm option.");

            var answered = client.Requests.OfType<AnswerCallbackQueryRequest>().ToList();
            Assert.AreEqual(1, answered.Count, "The callback query must be answered to stop the spinner.");
            Assert.AreEqual("cb-4", answered[0].CallbackQueryId, "The originating callback query must be answered.");
        }

        private static TelegramWebhookController NewController(
            FakeApprovalEngine engine, ICorrelationTokenService tokenService,
            out FakeTelegramBotClient client)
        {
            client = new FakeTelegramBotClient();
            var options = new TelegramChannelOptions(
                ChannelId, botToken: "bot-token", chatId: "1", TelegramTransportMode.Webhook,
                webhookUrl: "https://example.test/webhook/telegram/" + ChannelId,
                webhookSecretToken: SecretToken);

            var processor = new TelegramUpdateProcessor(
                engine, tokenService, new InMemoryInboxStore(TimeProvider.System),
                NullLogger<TelegramUpdateProcessor>.Instance);

            var services = new ServiceCollection();
            services.AddKeyedSingleton(ChannelId, options);
            services.AddKeyedSingleton<ITelegramBotClient>(ChannelId, client);
            var provider = services.BuildServiceProvider();

            return new TelegramWebhookController(provider, processor);
        }

        private static ICorrelationTokenService NewTokenService() =>
            new CorrelationTokenService(Options.Create(new CommsSettings
            {
                DefaultChannel = ChannelId,
                SigningKey = SigningKey,
            }));

        private static void SetRequest(TelegramWebhookController controller, string body, string presentedSecret)
        {
            var httpContext = new DefaultHttpContext();
            httpContext.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            httpContext.Request.ContentType = "application/json";
            if (presentedSecret != null)
            {
                httpContext.Request.Headers[SecretTokenHeader] = presentedSecret;
            }

            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        }

        // Telegram pushes snake_case JSON. Build the minimal callback_query update with the same
        // serializer the controller uses so the round-trip matches production.
        private static string CallbackUpdateJson(string callbackQueryId, string callbackData)
        {
            var update = new Update
            {
                CallbackQuery = new CallbackQuery
                {
                    Id = callbackQueryId,
                    Data = callbackData,
                    From = new User { Id = 1, FirstName = "tester" },
                },
            };

            return System.Text.Json.JsonSerializer.Serialize(update, JsonBotAPI.Options);
        }
    }
}
