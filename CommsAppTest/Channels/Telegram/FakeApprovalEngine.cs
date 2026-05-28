using Comms.App.Engine;
using Comms.Models;

namespace Comms.Tests.Channels.Telegram
{
    public sealed class FakeApprovalEngine : IApprovalEngine
    {
        public int CompleteCallCount { get; private set; }

        public string LastToken { get; private set; }

        public ApprovalOption LastOption { get; private set; }

        public bool CompleteResult { get; set; } = true;

        public Task<bool> CompleteAsync(string token, ApprovalOption selected, CancellationToken ct)
        {
            CompleteCallCount++;
            LastToken = token;
            LastOption = selected;
            return Task.FromResult(CompleteResult);
        }

        public Task<PendingTicket> CreatePendingAsync(ApprovalRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<Answer> AwaitAnswerAsync(Guid requestId, TimeSpan maxWait, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
