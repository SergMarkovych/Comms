namespace Comms.Types.Configurations
{
    // AB#758: age-based retention for the append-only SentMessages store. A background sweeper trims
    // rows older than RetentionDays so the table stays bounded; RetentionDays <= 0 disables retention.
    public sealed class SentOptions
    {
        public int RetentionDays { get; set; } = 30;

        public TimeSpan SweepInterval { get; set; } = TimeSpan.FromHours(1);
    }
}
