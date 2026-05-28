namespace Comms.Models;

public sealed record ApprovalRequest
{
    public Guid RequestId { get; init; } = Guid.NewGuid();
    public required string Prompt { get; init; }
    public string? Channel { get; init; }
    public Severity Severity { get; init; } = Severity.Info;
    public IReadOnlyList<ApprovalOption> Options { get; init; } = [];
}
