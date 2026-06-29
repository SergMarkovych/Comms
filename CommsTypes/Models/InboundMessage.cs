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
    }
}
