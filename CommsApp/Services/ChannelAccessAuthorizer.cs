using System.Security.Claims;
using Comms.App.Abstractions;
using Comms.App.Authentication;

namespace Comms.App.Services
{
    // Stateless: the decision is a pure function of the principal's channel claim and the target.
    public sealed class ChannelAccessAuthorizer : IChannelAccessAuthorizer
    {
        public bool IsAuthorized(ClaimsPrincipal user, string targetChannel)
        {
            if (user?.Identity == null || !user.Identity.IsAuthenticated)
            {
                // Unauthenticated (or null) => deny. The endpoints already RequireAuthenticatedUser, so
                // this is a defensive backstop.
                return false;
            }

            var claim = user.FindFirst(ApiKeyAuthenticationHandler.ChannelClaim)?.Value;
            if (string.IsNullOrEmpty(claim))
            {
                // Authenticated but unscoped: per-channel scoping is an ApiKey-scheme concept. A Bearer/
                // Entra caller carries no channel claim and, pre-AB#718, had full control-plane access
                // (the endpoints only RequireAuthenticatedUser), so it reaches every channel.
                return true;
            }

            // Admin reaches every channel, including the all-channels (null target) operations.
            if (string.Equals(claim, ApiKeyAuthenticationHandler.AdminChannel, StringComparison.Ordinal))
            {
                return true;
            }

            // A per-channel key reaches ONLY its own named channel. A null target is all-channels and
            // therefore admin-only, so a per-channel identity is denied it.
            return targetChannel != null
                && string.Equals(targetChannel, claim, StringComparison.Ordinal);
        }
    }
}
