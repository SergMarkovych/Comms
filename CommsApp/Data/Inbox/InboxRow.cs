using Comms.Models;

namespace Comms.App.Data.Inbox
{
    public class InboxRow
    {
        // The monotonic cursor sequence, assigned from the persistent InboxSequenceRow counter on
        // enqueue. This is the PRIMARY KEY but is deliberately NOT a database-generated identity:
        // acked rows are evicted, so a rowid/autoincrement key would be reused after the table empties
        // and a consumer polling with a stale cursor would silently skip the reissued sequence (data
        // loss). The value comes from the never-evicted counter instead, so it is monotonic across
        // both eviction and process restart.
        public long Sequence { get; set; }

        public Guid Id { get; set; }

        public string RunId { get; set; }

        public InboundKind Kind { get; set; }

        public string Text { get; set; }

        public DateTimeOffset ReceivedAtUtc { get; set; }

        public int? MessageThreadId { get; set; }

        // Nullable so SqliteSchemaReconciler can add it to a pre-existing table at startup (it refuses
        // NOT NULL columns on a populated table). A null value is matched ONLY by an all-channels poll,
        // never by a concrete-channel poll (see InboundMessage.ChannelId).
        public string ChannelId { get; set; }

        // Nullable for the same SqliteSchemaReconciler reason as ChannelId (see InboundMessage.RunShortId).
        public string RunShortId { get; set; }
    }
}
