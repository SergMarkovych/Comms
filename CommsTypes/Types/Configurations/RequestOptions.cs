namespace Comms.Types.Configurations
{
    public sealed class RequestOptions
    {
        public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromMinutes(5);

        public OnTimeout DefaultOnTimeout { get; set; } = OnTimeout.Reject;

        public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(15);

        public Dictionary<string, RequestPolicy> Policies { get; set; } = [];
    }
}
