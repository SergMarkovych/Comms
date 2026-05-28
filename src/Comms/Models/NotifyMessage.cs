namespace Comms.Models;

public sealed record NotifyMessage
{
    public required string Body { get; init; }
    public string? Channel { get; init; }
    public Severity Severity { get; init; } = Severity.Info;
}
