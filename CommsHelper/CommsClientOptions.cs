namespace Comms.Helper
{
    public sealed class CommsClientOptions
    {
        public const string SectionName = "CommsClient";

        public string BaseAddress { get; set; } = string.Empty;

        // Opt-in API key sent as the X-Comms-Api-Key header on every request when non-empty. Must match
        // the Comms service's Comms:ApiKey. Leave empty when the service has no key configured (local dev).
        // This is a SECRET — supply via user-secrets / environment, never a committed config file, and
        // never log it.
        public string ApiKey { get; set; } = string.Empty;

        public int PollWaitSeconds { get; set; } = 30;

        public TimeSpan MaxTotalWait { get; set; } = TimeSpan.FromHours(1);

        public TimeSpan RetryBackoff { get; set; } = TimeSpan.FromSeconds(2);
    }
}
