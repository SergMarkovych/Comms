using Comms.App.Channels.Telegram;
using Telegram.Bot.Requests;

namespace Comms.Tests.Channels.Telegram
{
    [TestClass]
    public class TelegramForumTopicServiceTests
    {
        private const string ChatId = "123456789";

        [TestMethod]
        public async Task CreateAsync_CreatesTopicOnConfiguredChat_ReturnsBotThreadId()
        {
            // Retrieve
            var client = new FakeTelegramBotClient();
            var service = NewService(client);

            // Capture
            var result = await service.CreateAsync("run-7 deploy", CancellationToken.None).ConfigureAwait(false);

            // Action
            var sent = SingleRequestOf<CreateForumTopicRequest>(client);

            // Assert
            Assert.IsTrue(result.IsSuccess, "Topic creation against the fake should succeed.");
            Assert.AreEqual(FakeTelegramBotClient.CreatedThreadId, result.Value,
                "CreateAsync must surface the bot client's MessageThreadId.");
            Assert.AreEqual("run-7 deploy", sent.Name, "Topic name should be forwarded verbatim.");
            Assert.AreEqual(ChatId, sent.ChatId.ToString(), "Topic must be created on the configured ChatId.");
        }

        [TestMethod]
        public async Task CreateAsync_BlankName_FailsWithoutCallingTelegram()
        {
            // Retrieve
            var client = new FakeTelegramBotClient();
            var service = NewService(client);

            // Capture
            var result = await service.CreateAsync("   ", CancellationToken.None).ConfigureAwait(false);

            // Action + Assert
            Assert.IsFalse(result.IsSuccess, "A blank name must fail validation.");
            Assert.AreEqual(0, client.Requests.OfType<CreateForumTopicRequest>().Count(),
                "A rejected name must not reach the Telegram client.");
        }

        [TestMethod]
        public async Task CloseAsync_ClosesTheGivenThreadIdOnConfiguredChat()
        {
            // Retrieve
            var client = new FakeTelegramBotClient();
            var service = NewService(client);

            // Capture
            var result = await service.CloseAsync(4242, CancellationToken.None).ConfigureAwait(false);

            // Action
            var sent = SingleRequestOf<CloseForumTopicRequest>(client);

            // Assert
            Assert.IsTrue(result.IsSuccess, "Closing a topic against the fake should succeed.");
            Assert.AreEqual(4242, sent.MessageThreadId, "CloseAsync must close the supplied thread id.");
            Assert.AreEqual(ChatId, sent.ChatId.ToString(), "Close must target the configured ChatId.");
        }

        [TestMethod]
        public async Task CreateAsync_TopicsUnsupported_NoOpsWithoutCallingTelegram()
        {
            var client = new FakeTelegramBotClient();
            var service = new TelegramForumTopicService(
                client, new TelegramChannelOptions("telegram", "bot-token", ChatId, supportsTopics: false));

            var result = await service.CreateAsync("run-7 deploy", CancellationToken.None).ConfigureAwait(false);

            Assert.IsTrue(result.IsSuccess, "A no-topic (DM) channel must succeed as a no-op.");
            Assert.AreEqual(0, result.Value, "A no-op create returns thread id 0 (no topic).");
            Assert.AreEqual(0, client.Requests.OfType<CreateForumTopicRequest>().Count(),
                "A no-topic channel must not call Telegram to create a forum topic.");
        }

        [TestMethod]
        public async Task CloseAsync_TopicsUnsupported_NoOpsWithoutCallingTelegram()
        {
            var client = new FakeTelegramBotClient();
            var service = new TelegramForumTopicService(
                client, new TelegramChannelOptions("telegram", "bot-token", ChatId, supportsTopics: false));

            var result = await service.CloseAsync(4242, CancellationToken.None).ConfigureAwait(false);

            Assert.IsTrue(result.IsSuccess, "A no-topic (DM) channel close must succeed as a no-op.");
            Assert.AreEqual(0, client.Requests.OfType<CloseForumTopicRequest>().Count(),
                "A no-topic channel must not call Telegram to close a forum topic.");
        }

        private static TelegramForumTopicService NewService(FakeTelegramBotClient client) =>
            new(client, new TelegramChannelOptions("telegram", "bot-token", ChatId));

        private static T SingleRequestOf<T>(FakeTelegramBotClient client)
        {
            var matching = client.Requests.OfType<T>().ToList();
            Assert.AreEqual(1, matching.Count, $"Expected exactly one {typeof(T).Name}; got {matching.Count}.");
            return matching[0];
        }
    }
}
