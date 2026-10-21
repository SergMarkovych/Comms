namespace Comms.Models
{
    public enum InboundKind
    {
        Goal,
        Answer,
        Control
    }

    public sealed record InboundMessage
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public required string RunId { get; init; }
        public required InboundKind Kind { get; init; }
        public required string Text { get; init; }
        public DateTimeOffset ReceivedAtUtc { get; init; }
        public int? MessageThreadId { get; init; }

        // The channel the message arrived on. Nullable for backward compatibility. A null value is
        // returned ONLY by an all-channels (null channelId) poll, never by a concrete-channel poll.
        // The receiver always stamps a concrete channel, so nulls are only legacy/pre-upgrade rows —
        // drain them via an all-channels poll before migrating a consumer to a concrete channelId.
        public string ChannelId { get; init; }

        // An answer sent outside a forum topic may name its run explicitly: "/answer <shortId> <text>".
        // This is a HINT: the leading token when it looks like a run id prefix, upper-cased (6–26
        // Crockford base32 chars). Text is never edited and still starts with that token. Comms keeps
        // no run registry, so it does NOT validate that a run exists: the consumer resolves the prefix
        // among runs bound to ChannelId, strips it from Text only on a match, and replies when it is
        // ambiguous or unknown. Null for every other message, including all in-topic messages.
        public string RunShortId { get; init; }
    }
}
