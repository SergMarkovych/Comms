using Comms.App.Abstractions;
using Comms.App.Data.Sent;
using Comms.Models;
using Comms.Tests.Store;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Sent
{
    [TestClass]
    public class InMemorySentMessageStoreTests
    {
        private FixedTimeProvider _time;

        [TestInitialize]
        public void Initialize() =>
            _time = new FixedTimeProvider(new DateTimeOffset(2026, 6, 30, 12, 0, 0, TimeSpan.Zero));

        private ISentMessageStore NewStore() => new InMemorySentMessageStore(_time);

        private static SentMessage Message(long messageId, long chatId, string channelId, string text) =>
            new()
            {
                MessageId = messageId,
                ChatId = chatId,
                ChannelId = channelId,
                Text = text,
            };

        [TestMethod]
        public async Task RecordThenRead_RoundTripsFields()
        {
            var store = NewStore();
            await store.RecordAsync(Message(42, 123456789, "cha", "delivered"), CancellationToken.None)
                .ConfigureAwait(false);

            var rows = await store.ReadAsync(channelId: null, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, rows.Count, "The recorded message should be read back.");
            Assert.AreEqual(42, rows[0].MessageId, "MessageId should round-trip.");
            Assert.AreEqual(123456789, rows[0].ChatId, "ChatId should round-trip.");
            Assert.AreEqual("cha", rows[0].ChannelId, "ChannelId should round-trip.");
            Assert.AreEqual("delivered", rows[0].Text, "Text should round-trip.");
            Assert.AreEqual(_time.GetUtcNow(), rows[0].SentAt, "SentAt should be stamped from the time provider.");
        }

        [TestMethod]
        public async Task Read_WithChannelId_ReturnsOnlyMatchingChannel()
        {
            var store = NewStore();
            await store.RecordAsync(Message(1, 100, "cha", "for cha"), CancellationToken.None).ConfigureAwait(false);
            await store.RecordAsync(Message(2, 200, "chb", "for chb"), CancellationToken.None).ConfigureAwait(false);

            var rows = await store.ReadAsync("cha", CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(1, rows.Count, "Only the matching channel's rows should be returned.");
            Assert.AreEqual("for cha", rows[0].Text, "The returned row must belong to the requested channel.");
        }

        [TestMethod]
        public async Task Read_NullChannelId_ReturnsAllChannels()
        {
            var store = NewStore();
            await store.RecordAsync(Message(1, 100, "cha", "for cha"), CancellationToken.None).ConfigureAwait(false);
            await store.RecordAsync(Message(2, 200, "chb", "for chb"), CancellationToken.None).ConfigureAwait(false);

            var rows = await store.ReadAsync(channelId: null, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual(2, rows.Count, "An unscoped read must return every channel's rows.");
        }
    }
}
