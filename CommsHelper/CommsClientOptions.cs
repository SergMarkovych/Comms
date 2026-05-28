namespace Comms.Helper
{
    public sealed class CommsClientOptions
    {
        public const string SectionName = "CommsClient";

        public string BaseAddress { get; set; } = string.Empty;

        public int PollWaitSeconds { get; set; } = 30;

        public TimeSpan MaxTotalWait { get; set; } = TimeSpan.FromHours(1);

        public TimeSpan RetryBackoff { get; set; } = TimeSpan.FromSeconds(2);
    }
}
