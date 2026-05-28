namespace Comms.Models
{
    public sealed record NotifyMessage
    {
        public required string Text { get; init; }
        public string ChannelId { get; init; }
        public Severity Severity { get; init; } = Severity.Info;
    }
}
