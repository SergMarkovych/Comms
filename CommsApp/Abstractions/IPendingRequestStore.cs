using Comms.App.Data.Requests;
using Comms.Models;

namespace Comms.App.Abstractions
{
    public interface IPendingRequestStore
    {
        Task SaveAsync(ApprovalRequest request, string correlationToken, CancellationToken ct);

        Task<bool> TryCompleteAsync(Guid requestId, Answer answer, CancellationToken ct);

        Task<ApprovalRequest> FindAsync(Guid requestId, CancellationToken ct);

        Task<IReadOnlyList<ApprovalRequest>> GetPendingAsync(CancellationToken ct);

        // Row-level read used by the wait/resume engine: it must see Status + the resolved
        // Answer fields (reply-before-wait race, rehydrate after restart) which the domain
        // ApprovalRequest does not carry. Returns null when the row is unknown.
        Task<PendingRequestRow> GetRowAsync(Guid requestId, CancellationToken ct);

        // Row-level read used by the timeout sweeper: it needs each pending row's Deadline +
        // DefaultOnTimeout, neither of which lives on the domain ApprovalRequest.
        Task<IReadOnlyList<PendingRequestRow>> GetPendingRowsAsync(CancellationToken ct);
    }
}
