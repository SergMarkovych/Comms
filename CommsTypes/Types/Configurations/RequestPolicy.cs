namespace Comms.Types.Configurations
{
    public sealed class RequestPolicy
    {
        public TimeSpan? Timeout { get; set; }

        public OnTimeout? OnTimeout { get; set; }
    }
}
