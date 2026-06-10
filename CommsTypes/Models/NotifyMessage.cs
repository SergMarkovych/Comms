namespace Comms.Models
{
    public sealed record NotifyMessage
    {
        public required string Text { get; init; }
        public string ChannelId { get; init; }
        public Severity Severity { get; init; } = Severity.Info;

        // When set, the notification is threaded into this Telegram forum topic; null routes to the
        // group root (General). Per-run topic addressing (ADR-0007 item 3).
        public int? MessageThreadId { get; init; }
    }
}
