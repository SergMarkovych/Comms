namespace Comms.App.Data.Inbox
{
    // The persistent monotonic-sequence counter. Exactly one row exists (Id == 1); LastSequence is
    // the highest sequence ever assigned to an inbox message. This row is NEVER evicted, so the
    // sequence keeps climbing even after every message row has been acked and deleted, and survives
    // a process restart. Reusing the message-table rowid as the cursor would reset after eviction
    // and cause silent message loss for a consumer holding a stale cursor.
    public class InboxSequenceRow
    {
        public int Id { get; set; }

        public long LastSequence { get; set; }
    }
}
