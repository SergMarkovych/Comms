using System.ComponentModel.DataAnnotations;

namespace Comms.Models
{
    public sealed record CreateTopicRequest
    {
        [Required]
        [StringLength(100)]
        public required string RunId { get; init; }

        [Required]
        [StringLength(128)]
        public required string Name { get; init; }
    }
}
