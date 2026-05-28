using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.Extensions.Options;

namespace Comms.Tests.Store
{
    internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    internal static class PendingRequestStoreTestData
    {
        public static IOptions<CommsSettings> Settings()
        {
            return Microsoft.Extensions.Options.Options.Create(new CommsSettings
            {
                DefaultChannel = "telegram",
                SigningKey = "test-key",
                Requests = new RequestOptions
                {
                    DefaultTimeout = TimeSpan.FromMinutes(5),
                    DefaultOnTimeout = OnTimeout.Reject,
                },
            });
        }

        public static ApprovalRequest Request(string channelId = "telegram", string question = "Approve deploy?")
        {
            return new ApprovalRequest
            {
                Question = question,
                ChannelId = channelId,
                PolicyName = null,
                Severity = Severity.Warning,
                Choices = YesNo.Choices,
            };
        }

        public static Answer ConfirmAnswer(Guid requestId, DateTimeOffset answeredAtUtc)
        {
            return new Answer
            {
                RequestId = requestId,
                SelectedOption = YesNo.Confirm,
                AnsweredAtUtc = answeredAtUtc,
                Outcome = AnswerOutcome.Answered,
            };
        }

        public static Answer DenyAnswer(Guid requestId, DateTimeOffset answeredAtUtc)
        {
            return new Answer
            {
                RequestId = requestId,
                SelectedOption = YesNo.Deny,
                AnsweredAtUtc = answeredAtUtc,
                Outcome = AnswerOutcome.Answered,
            };
        }

        public static Answer TimedOutAnswer(Guid requestId, DateTimeOffset answeredAtUtc)
        {
            return new Answer
            {
                RequestId = requestId,
                SelectedOption = null,
                AnsweredAtUtc = answeredAtUtc,
                Outcome = AnswerOutcome.TimedOut,
            };
        }
    }
}
