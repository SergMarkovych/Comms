namespace Comms.Abstractions;

public interface IInboundReceiver
{
    Task<bool> HandleInboundAsync(string correlationToken, string selectedOptionId, CancellationToken ct);
}
