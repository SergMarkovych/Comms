using System.Security.Claims;

namespace Comms.App.Abstractions
{
    // Authorizes a channel-scoped operation against the authenticated identity's channel claim
    // (ApiKeyAuthenticationHandler.ChannelClaim). The admin key reaches every channel including the
    // all-channels (null target) operations; a per-channel key reaches only its own named channel and
    // is never allowed an all-channels operation. See ADR-0008 / AB#718.
    public interface IChannelAccessAuthorizer
    {
        // targetChannel is the EFFECTIVE channel the operation acts on (default-resolved by the caller);
        // null means "all channels", which is admin-only. Returns false for an absent/empty claim.
        bool IsAuthorized(ClaimsPrincipal user, string targetChannel);
    }
}
