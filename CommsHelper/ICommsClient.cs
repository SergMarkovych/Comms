using Comms.Models;

namespace Comms.Helper
{
    public interface ICommsClient
    {
        Task NotifyAsync(NotifyMessage msg, CancellationToken ct);

        Task<Answer> AskAsync(ApprovalRequest request, CancellationToken ct);
    }
}
