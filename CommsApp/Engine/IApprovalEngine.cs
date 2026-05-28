using Comms.Models;

namespace Comms.App.Engine
{
    public interface IApprovalEngine
    {
        Task<PendingTicket> CreatePendingAsync(ApprovalRequest request, CancellationToken ct);

        Task<Answer> AwaitAnswerAsync(Guid requestId, TimeSpan maxWait, CancellationToken ct);

        Task<bool> CompleteAsync(string token, ApprovalOption selected, CancellationToken ct);
    }
}
