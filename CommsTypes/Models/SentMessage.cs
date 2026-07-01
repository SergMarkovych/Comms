namespace Comms.Models
{
    public sealed record SentMessage
    {
        public required long MessageId { get; init; }
        public required long ChatId { get; init; }
        public required string Text { get; init; }
        public required string ChannelId { get; init; }
        public DateTimeOffset SentAt { get; init; }
    }
}
