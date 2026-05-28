namespace Comms.Models;

public sealed record Answer
{
    public required Guid RequestId { get; init; }
    public required string SelectedOptionId { get; init; }
    public bool TimedOut { get; init; }
}
