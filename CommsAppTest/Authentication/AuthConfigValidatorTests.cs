using System;
using Comms.App.Authentication;
using Comms.Types.Configurations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Authentication
{
    // Fail-fast startup validation (ADR-0008): a half-configured identity scheme must crash startup,
    // never boot in a broken state. An empty Comms:ApiKey under Mode=ApiKey is intentionally NOT a
    // validation error — it fails closed at runtime (see ApiKeyAuthenticationHandlerTests).
    [TestClass]
    public class AuthConfigValidatorTests
    {
        [TestMethod]
        public void EntraMode_WithoutAuthority_Throws()
        {
            var auth = new AuthSettings
            {
                Mode = AuthMode.Entra,
                Entra = new EntraSettings { Authority = string.Empty, Audience = "api://comms" },
            };

            var ex = Assert.ThrowsExactly<InvalidOperationException>(() => AuthConfigValidator.Validate(auth));

            StringAssert.Contains(ex.Message, "Authority",
                $"Failure should name the missing Entra setting; got '{ex.Message}'.");
        }

        [TestMethod]
        public void BothMode_WithoutAudience_Throws()
        {
            var auth = new AuthSettings
            {
                Mode = AuthMode.Both,
                Entra = new EntraSettings { Authority = "https://login/tenant/v2.0", Audience = string.Empty },
            };

            var ex = Assert.ThrowsExactly<InvalidOperationException>(() => AuthConfigValidator.Validate(auth));

            StringAssert.Contains(ex.Message, "Audience",
                $"Failure should name the missing Entra setting; got '{ex.Message}'.");
        }

        [TestMethod]
        public void UnknownMode_Throws()
        {
            var auth = new AuthSettings { Mode = (AuthMode)999 };

            var ex = Assert.ThrowsExactly<InvalidOperationException>(() => AuthConfigValidator.Validate(auth));

            StringAssert.Contains(ex.Message, "Mode",
                $"Failure should name the unrecognized Mode; got '{ex.Message}'.");
        }

        // Empty key under ApiKey mode is valid config — it fails closed at runtime, not at startup.
        [TestMethod]
        public void ApiKeyMode_EmptyKey_DoesNotThrow()
        {
            var auth = new AuthSettings { Mode = AuthMode.ApiKey };

            AuthConfigValidator.Validate(auth);
        }

        [TestMethod]
        public void EntraMode_WithAuthorityAndAudience_DoesNotThrow()
        {
            var auth = new AuthSettings
            {
                Mode = AuthMode.Entra,
                Entra = new EntraSettings
                {
                    Authority = "https://login.microsoftonline.com/tenant/v2.0",
                    Audience = "api://comms",
                },
            };

            AuthConfigValidator.Validate(auth);
        }
    }
}
