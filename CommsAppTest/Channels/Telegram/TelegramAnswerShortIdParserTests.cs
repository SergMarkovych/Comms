using Comms.App.Channels.Telegram;

namespace Comms.Tests.Channels.Telegram
{
    // AB#840: an out-of-topic "/answer <shortId> <text>" addresses a run by a case-insensitive prefix of
    // its ULID (min 6 chars). Comms only splits the token off; the consumer resolves it to a run.
    [TestClass]
    public class TelegramAnswerShortIdParserTests
    {
        [TestMethod]
        [DataRow("01K2ABCD yes", "01K2ABCD", "yes")]
        [DataRow("01k2abcd yes please", "01K2ABCD", "yes please")]
        [DataRow("01K2AB   use the second option", "01K2AB", "use the second option")]
        [DataRow("01K2ABCDEFGHJKMNPQRSTVWXYZ done", "01K2ABCDEFGHJKMNPQRSTVWXYZ", "done")]
        [DataRow("7ZZZZZ ok", "7ZZZZZ", "ok")]
        public void ShortIdThenText_SplitsAndNormalizesToUpperCase(string payload, string expectedShortId, string expectedText)
        {
            var extracted = TelegramMessageParser.TryExtractRunShortId(payload, out var shortId, out var answer);

            Assert.IsTrue(extracted, $"'{payload}' leads with a run short id and must be split.");
            Assert.AreEqual(expectedShortId, shortId, "The short id must be upper-cased (ULIDs are canonical upper-case).");
            Assert.AreEqual(expectedText, answer, "The answer text must be the remainder, trimmed.");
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
            var extracted = TelegramMessageParser.TryExtractRunShortId(payload, out var shortId, out var answer);

            Assert.IsFalse(extracted, $"'{payload}' must stay a plain answer (no short id split).");
            Assert.IsNull(shortId, "No short id may be reported when nothing was split.");
            Assert.IsNull(answer, "No remainder may be reported when nothing was split.");
        }
    }
}
