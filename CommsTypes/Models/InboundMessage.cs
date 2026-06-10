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
    }
}
