using Comms.Models;

namespace Comms.Abstractions;

public interface INotificationChannel
{
    Task SendAsync(NotifyMessage msg, CancellationToken ct);

    Task AskAsync(ApprovalRequest request, string correlationToken, CancellationToken ct);
}
