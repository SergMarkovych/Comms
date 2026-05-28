using System.Collections.Concurrent;
using Comms.App.Abstractions;
using Comms.Models;

namespace Comms.Tests.Business.Comms
{
    public sealed class FakeNotificationChannel : INotificationChannel
    {
        public ConcurrentQueue<NotifyMessage> Sent { get; } = new();

        public ConcurrentQueue<(ApprovalRequest Request, string Token)> Asked { get; } = new();

        public Task SendAsync(NotifyMessage msg, CancellationToken ct)
        {
            Sent.Enqueue(msg);
            return Task.CompletedTask;
        }

        public Task AskAsync(ApprovalRequest request, string correlationToken, CancellationToken ct)
        {
            Asked.Enqueue((request, correlationToken));
            return Task.CompletedTask;
        }
    }
}
