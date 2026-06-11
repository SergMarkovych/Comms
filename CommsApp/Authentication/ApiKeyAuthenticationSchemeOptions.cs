using Microsoft.AspNetCore.Authentication;

namespace Comms.App.Authentication
{
    public sealed class ApiKeyAuthenticationSchemeOptions : AuthenticationSchemeOptions
    {
        public string ConfiguredApiKey { get; set; } = string.Empty;

        public bool DevOpenWhenUnconfigured { get; set; }
    }
}
