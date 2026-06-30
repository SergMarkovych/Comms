using Microsoft.AspNetCore.Authentication;

namespace Comms.App.Authentication
{
    public sealed class ApiKeyAuthenticationSchemeOptions : AuthenticationSchemeOptions
    {
        public string ConfiguredApiKey { get; set; } = string.Empty;

        // Optional per-channel keys (channelId -> key), populated from each channel's
        // Settings["ApiKey"] in AddCommsAuthentication. A match authorizes ONLY that channel; the admin
        // ConfiguredApiKey above remains the only all-channels identity. Empty when no channel defines a
        // key, in which case the admin key is the sole valid credential (back-compat).
        public Dictionary<string, string> ChannelKeys { get; set; } = [];
    }
}
