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

        // AB#840 run short id bounds: a 6-char minimum keeps prefixes meaningfully selective; 26 is a
        // whole ULID. The alphabet is ULID's Crockford base32 (no I, L, O, U).
        private const int MinRunShortIdLength = 6;
        private const int MaxRunShortIdLength = 26;
        private const string CrockfordBase32 = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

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

        // AB#840: an /answer outside a forum topic may name its run as "/answer <shortId> <text>", where
        // shortId is a case-insensitive prefix of the run's ULID. Comms keeps no run registry, so it only
        // splits the token off and the consumer resolves it within the channel. The token must look like
        // a ULID prefix (6-26 Crockford base32 chars, first char 0-7 because a ULID's 48-bit timestamp
        // caps it at '7') AND be followed by answer text; anything else stays a plain answer, so common
        // answers ("yes", "accept the change") are never misread as an id.
        public static bool TryExtractRunShortId(string answerPayload, out string runShortId, out string answerText)
        {
            runShortId = null;
            answerText = null;

            if (string.IsNullOrWhiteSpace(answerPayload))
            {
                return false;
            }

            var split = answerPayload.Trim().Split((char[])null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (split.Length < 2 || !IsRunShortId(split[0]))
            {
                return false;
            }

            runShortId = split[0].ToUpperInvariant();
            answerText = split[1].Trim();
            return true;
        }

        private static bool IsRunShortId(string token)
        {
            if (token.Length is < MinRunShortIdLength or > MaxRunShortIdLength || token[0] is < '0' or > '7')
            {
                return false;
            }

            foreach (var c in token)
            {
                if (!CrockfordBase32.Contains(char.ToUpperInvariant(c), StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        // A /goal with no thread starts a new run; mint a fresh run id. Kept as a string everywhere
        // (the inbox + AQueen consumer treat run ids as opaque), so the source format is free to change.
        public static string NewRunId() => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
    }
}
