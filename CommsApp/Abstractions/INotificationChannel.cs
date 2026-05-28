using Comms.Models;

namespace Comms.App.Abstractions
{
    public interface INotificationChannel
    {
        Task SendAsync(NotifyMessage msg, CancellationToken ct);

        Task AskAsync(ApprovalRequest request, string correlationToken, CancellationToken ct);
    }
}
