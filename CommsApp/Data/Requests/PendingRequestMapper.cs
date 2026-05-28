using System.Text.Json;
using Comms.Models;
using Comms.Types.Configurations;

namespace Comms.App.Data.Requests
{
    public static class PendingRequestMapper
    {
        private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web);

        public static PendingRequestRow ToRow(
            ApprovalRequest request,
            string correlationToken,
            RequestOptions requestOptions,
            DateTimeOffset nowUtc)
        {
            var (timeout, onTimeout) = ResolvePolicy(request.PolicyName, requestOptions);

            return new PendingRequestRow
            {
                RequestId = request.RequestId,
                CorrelationToken = correlationToken,
                ChannelId = request.ChannelId,
                Payload = JsonSerializer.Serialize(request, PayloadOptions),
                Status = PendingRequestStatus.Pending,
                Deadline = nowUtc.Add(timeout),
                DefaultOnTimeout = onTimeout.ToString(),
                CreatedAtUtc = nowUtc,
            };
        }

        public static ApprovalRequest ToRequest(PendingRequestRow row)
        {
            return JsonSerializer.Deserialize<ApprovalRequest>(row.Payload, PayloadOptions);
        }

        public static Answer ToAnswer(PendingRequestRow row)
        {
            if (row.Status == PendingRequestStatus.Pending)
            {
                return null;
            }

            var outcome = row.Status == PendingRequestStatus.TimedOut
                ? AnswerOutcome.TimedOut
                : AnswerOutcome.Answered;

            return new Answer
            {
                RequestId = row.RequestId,
                SelectedOption = row.SelectedOptionId == null
                    ? null
                    : new ApprovalOption(row.SelectedOptionId, row.SelectedOptionLabel),
                AnsweredAtUtc = row.AnsweredAtUtc ?? row.Deadline,
                Outcome = outcome,
            };
        }

        public static void ApplyAnswer(PendingRequestRow row, Answer answer)
        {
            row.Status = answer.Outcome == AnswerOutcome.TimedOut
                ? PendingRequestStatus.TimedOut
                : PendingRequestStatus.Answered;
            row.SelectedOptionId = answer.SelectedOption?.Id;
            row.SelectedOptionLabel = answer.SelectedOption?.Label;
            row.AnsweredAtUtc = answer.AnsweredAtUtc;
            row.AnswerOutcome = answer.Outcome.ToString();
        }

        private static (TimeSpan Timeout, OnTimeout OnTimeout) ResolvePolicy(
            string policyName,
            RequestOptions requestOptions)
        {
            if (!string.IsNullOrWhiteSpace(policyName)
                && requestOptions.Policies.TryGetValue(policyName, out var policy))
            {
                return (
                    policy.Timeout ?? requestOptions.DefaultTimeout,
                    policy.OnTimeout ?? requestOptions.DefaultOnTimeout);
            }

            return (requestOptions.DefaultTimeout, requestOptions.DefaultOnTimeout);
        }
    }
}
