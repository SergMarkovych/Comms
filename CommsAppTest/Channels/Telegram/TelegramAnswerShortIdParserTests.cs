using Comms.App.Channels.Telegram;

namespace Comms.Tests.Channels.Telegram
{
    // AB#840: an out-of-topic "/answer <shortId> <text>" addresses a run by a case-insensitive prefix of
    // its ULID (min 6 chars). Comms only reports the token as a hint; the consumer resolves it to a run.
    [TestClass]
    public class TelegramAnswerShortIdParserTests
    {
        [TestMethod]
        [DataRow("01K2ABCD yes", "01K2ABCD")]
        [DataRow("01k2abcd yes please", "01K2ABCD")]
        [DataRow("01K2AB   use the second option", "01K2AB")]
        [DataRow("01K2ABCDEFGHJKMNPQRSTVWXYZ done", "01K2ABCDEFGHJKMNPQRSTVWXYZ")]
        [DataRow("7ZZZZZ ok", "7ZZZZZ")]
        public void ShortIdThenText_ReportsUpperCasedShortId(string payload, string expectedShortId)
        {
            var extracted = TelegramMessageParser.TryExtractRunShortId(payload, out var shortId);

            Assert.IsTrue(extracted, $"'{payload}' leads with a run short id and must yield a hint.");
            Assert.AreEqual(expectedShortId, shortId, "The short id must be upper-cased (ULIDs are canonical upper-case).");
        }

        [TestMethod]
        [DataRow("yes")]
        [DataRow("accept the change")]
        [DataRow("deferred until monday")]
        [DataRow("01K2A yes")]
        [DataRow("01K2ABCDEFGHJKMNPQRSTVWXYZ0 yes")]
        [DataRow("8ZZZZZ yes")]
        [DataRow("01K2ABCI yes")]
        [DataRow("01K2ABCL yes")]
        [DataRow("01K2ABCO yes")]
        [DataRow("01K2ABCU yes")]
        [DataRow("01K2-ABCD yes")]
        [DataRow("01K2ABCD")]
        [DataRow("")]
        public void NotAShortIdPlusText_IsLeftAlone(string payload)
        {
            var extracted = TelegramMessageParser.TryExtractRunShortId(payload, out var shortId);

            Assert.IsFalse(extracted, $"'{payload}' must stay a plain answer (no short id hint).");
            Assert.IsNull(shortId, "No short id may be reported for a plain answer.");
        }
    }
}
