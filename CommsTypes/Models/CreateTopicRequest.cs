using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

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

        // Optional: create the topic in this channel's chat. Null/empty => the default channel (the
        // backward-compatible behavior). Omitted from the wire when null so the legacy (no-channel)
        // request body stays byte-for-byte identical to before this field existed.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ChannelId { get; init; }
    }
}
