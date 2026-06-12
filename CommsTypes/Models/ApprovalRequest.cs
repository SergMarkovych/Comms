using System.ComponentModel.DataAnnotations;

namespace Comms.Models
{
    public sealed record ApprovalRequest
    {
        public Guid RequestId { get; init; } = Guid.NewGuid();

        [Required]
        [StringLength(2000)]
        public required string Question { get; init; }
        public IReadOnlyList<ApprovalOption> Choices { get; init; } = [];
        public string ChannelId { get; init; }
        public string PolicyName { get; init; }
        public Severity Severity { get; init; } = Severity.Info;

        public string AgentId { get; init; }

        public string Tool { get; init; }
    }
}
