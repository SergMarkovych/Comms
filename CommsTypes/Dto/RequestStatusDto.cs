using Comms.Models;

namespace Comms.Dto
{
    public sealed class RequestStatusDto
    {
        public Guid RequestId { get; set; }

        public string Status { get; set; }

        // Populated only once the request is resolved (answered or timed out); null while pending.
        public Answer Answer { get; set; }
    }
}
