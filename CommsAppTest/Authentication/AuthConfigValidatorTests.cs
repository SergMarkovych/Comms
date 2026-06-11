using System;
using Comms.App.Authentication;
using Comms.Types.Configurations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Authentication
{
    // Fail-closed startup validation (ADR-0008): auth misconfiguration must crash startup, never
    // default-off. These drive the composition-time validator directly.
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

            var ex = Assert.ThrowsExactly<InvalidOperationException>(
                () => AuthConfigValidator.Validate(auth, apiKey: "k", isProduction: false));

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

            var ex = Assert.ThrowsExactly<InvalidOperationException>(
                () => AuthConfigValidator.Validate(auth, apiKey: "k", isProduction: false));

            StringAssert.Contains(ex.Message, "Audience",
                $"Failure should name the missing Entra setting; got '{ex.Message}'.");
        }

        [TestMethod]
        public void Production_ApiKeyMode_EmptyKey_Throws()
        {
            var auth = new AuthSettings { Mode = AuthMode.ApiKey };

            var ex = Assert.ThrowsExactly<InvalidOperationException>(
                () => AuthConfigValidator.Validate(auth, apiKey: string.Empty, isProduction: true));

            StringAssert.Contains(ex.Message, "ApiKey",
                $"Failure should explain the prod empty-key trap; got '{ex.Message}'.");
        }

        [TestMethod]
        public void NonProduction_ApiKeyMode_EmptyKey_DoesNotThrow()
        {
            var auth = new AuthSettings { Mode = AuthMode.ApiKey };

            AuthConfigValidator.Validate(auth, apiKey: string.Empty, isProduction: false);
        }

        [TestMethod]
        public void UnknownMode_Throws()
        {
            var auth = new AuthSettings { Mode = (AuthMode)999 };

            var ex = Assert.ThrowsExactly<InvalidOperationException>(
                () => AuthConfigValidator.Validate(auth, apiKey: "k", isProduction: false));

            StringAssert.Contains(ex.Message, "Mode",
                $"Failure should name the unrecognized Mode; got '{ex.Message}'.");
        }

        [TestMethod]
        public void ApiKeyMode_ConfiguredKey_DoesNotThrow()
        {
            var auth = new AuthSettings { Mode = AuthMode.ApiKey };

            AuthConfigValidator.Validate(auth, apiKey: "configured", isProduction: true);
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

            AuthConfigValidator.Validate(auth, apiKey: string.Empty, isProduction: true);
        }
    }
}
