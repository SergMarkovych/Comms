using System.Globalization;
using Comms.Models;

namespace Comms.App.Channels.Telegram
{
    // Parses an owner Telegram message into the inbound verb + payload the inbox stores (ADR-0007:
    // exactly three message kinds). The leading token selects the kind; the remainder is the Text.
    // Identity is NOT derived from text — authz lives in the processor and compares the chat id.
    public static class TelegramMessageParser
    {
        // The control sub-commands the run accepts. Anything else after /control is rejected so a
        // typo can never resume/stop a run by accident.
        private static readonly string[] ControlVerbs = ["stop", "pause", "resume", "status"];

        // Returns true and sets kind/text when the message carries one of the three known verbs with
        // a usable payload; false (ignore, optionally reply help) otherwise.
        public static bool TryParse(string messageText, out InboundKind kind, out string text)
        {
            kind = default;
            text = null;

            if (string.IsNullOrWhiteSpace(messageText))
            {
                return false;
            }

            var trimmed = messageText.Trim();
            var split = trimmed.Split((char[])null, 2, StringSplitOptions.RemoveEmptyEntries);
            var verb = split[0];
            var payload = split.Length > 1 ? split[1].Trim() : string.Empty;

            switch (verb.ToLowerInvariant())
            {
                case "/goal":
                    if (payload.Length == 0)
                    {
                        return false;
                    }

                    kind = InboundKind.Goal;
                    text = payload;
                    return true;

                case "/answer":
                    if (payload.Length == 0)
                    {
                        return false;
                    }

                    kind = InboundKind.Answer;
                    text = payload;
                    return true;

                case "/control":
                    var subCommand = payload.ToLowerInvariant();
                    if (!ControlVerbs.Contains(subCommand, StringComparer.Ordinal))
                    {
                        return false;
                    }

                    kind = InboundKind.Control;
                    text = subCommand;
                    return true;

                default:
                    return false;
            }
        }

        // A /goal with no thread starts a new run; mint a fresh run id. Kept as a string everywhere
        // (the inbox + AQueen consumer treat run ids as opaque), so the source format is free to change.
        public static string NewRunId() => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
    }
}
