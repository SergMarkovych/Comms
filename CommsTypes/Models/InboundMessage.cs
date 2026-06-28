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

        // The channel the message arrived on. Nullable for backward compatibility: a null value is
        // treated as the default channel by the read path, so existing single-channel callers and
        // pre-upgrade rows keep working until the receiver stamps a concrete channel.
        public string ChannelId { get; init; }
    }
}
