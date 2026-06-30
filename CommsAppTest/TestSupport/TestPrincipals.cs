using System.Security.Claims;
using Comms.App.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Comms.Tests.TestSupport
{
    // Builds ClaimsPrincipals carrying the channel claim the ApiKeyAuthenticationHandler issues, so
    // direct-controller unit tests can supply the identity the auth layer would (admin key => "*";
    // a per-channel key => its channelId). Mirrors production: a single admin key authenticates as "*".
    internal static class TestPrincipals
    {
        public static ClaimsPrincipal Admin() => ForChannel(ApiKeyAuthenticationHandler.AdminChannel);

        public static ClaimsPrincipal ForChannel(string channel)
        {
            var identity = new ClaimsIdentity(
                [new Claim(ApiKeyAuthenticationHandler.ChannelClaim, channel)],
                ApiKeyAuthenticationHandler.SchemeName);
            return new ClaimsPrincipal(identity);
        }

        // An UNAUTHENTICATED identity (no authentication type => Identity.IsAuthenticated == false).
        public static ClaimsPrincipal None() => new(new ClaimsIdentity());

        // An AUTHENTICATED identity with NO channel claim — what a Bearer/Entra caller carries. The
        // non-null authentication type makes Identity.IsAuthenticated == true.
        public static ClaimsPrincipal AuthenticatedNoChannel() =>
            new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "entra-user")], "Bearer"));

        public static ControllerContext ContextFor(ClaimsPrincipal user) =>
            new() { HttpContext = new DefaultHttpContext { User = user } };
    }
}
