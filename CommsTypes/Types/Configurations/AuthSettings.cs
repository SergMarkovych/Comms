namespace Comms.Types.Configurations
{
    public sealed class AuthSettings
    {
        public const string SectionName = "Comms:Auth";

        public AuthMode Mode { get; set; } = AuthMode.ApiKey;

        public EntraSettings Entra { get; set; } = new();
    }
}
