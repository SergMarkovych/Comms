namespace Comms.Models
{
    public enum AnswerOutcome
    {
        Answered,
        TimedOut
    }

    public sealed record Answer
    {
        public required Guid RequestId { get; init; }
        public ApprovalOption SelectedOption { get; init; }
        public required DateTimeOffset AnsweredAtUtc { get; init; }
        public required AnswerOutcome Outcome { get; init; }

        public bool IsConfirmed =>
            Outcome == AnswerOutcome.Answered
            && SelectedOption is not null
            && SelectedOption.Id == YesNo.Confirm.Id;
    }
}
