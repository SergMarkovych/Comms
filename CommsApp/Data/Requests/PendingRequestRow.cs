namespace Comms.App.Data.Requests
{
    public class PendingRequestRow
    {
        public Guid RequestId { get; set; }

        public string CorrelationToken { get; set; }

        public string ChannelId { get; set; }

        // Opaque serialized ApprovalRequest payload; the store never branches on its
        // contents (domain-blind). Kept verbatim so the request can be re-sent/inspected.
        public string Payload { get; set; }

        public PendingRequestStatus Status { get; set; }

        public DateTimeOffset Deadline { get; set; }

        public string DefaultOnTimeout { get; set; }

        public DateTimeOffset CreatedAtUtc { get; set; }

        public string SelectedOptionId { get; set; }

        public string SelectedOptionLabel { get; set; }

        public DateTimeOffset? AnsweredAtUtc { get; set; }

        public string AnswerOutcome { get; set; }
    }
}
