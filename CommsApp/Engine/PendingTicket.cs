namespace Comms.App.Engine
{
    public sealed record PendingTicket(Guid RequestId, string Token);
}
