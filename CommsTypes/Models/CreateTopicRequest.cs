namespace Comms.Models
{
    public sealed record CreateTopicRequest
    {
        public required string RunId { get; init; }
        public required string Name { get; init; }
    }
}
