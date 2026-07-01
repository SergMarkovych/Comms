namespace Comms.App.Data.Sent
{
    public class SentMessageRow
    {
        public Guid Id { get; set; }

        public long MessageId { get; set; }

        public long ChatId { get; set; }

        public string ChannelId { get; set; }

        public string Text { get; set; }

        public DateTimeOffset SentAt { get; set; }
    }
}
