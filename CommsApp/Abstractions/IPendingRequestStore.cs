using Comms.Models;

namespace Comms.App.Abstractions
{
    public interface IPendingRequestStore
    {
        Task SaveAsync(ApprovalRequest request, string correlationToken, CancellationToken ct);

        Task<bool> TryCompleteAsync(Guid requestId, Answer answer, CancellationToken ct);

        Task<ApprovalRequest> FindAsync(Guid requestId, CancellationToken ct);

        Task<IReadOnlyList<ApprovalRequest>> GetPendingAsync(CancellationToken ct);
    }
}
