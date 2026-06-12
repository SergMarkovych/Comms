using System;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using Comms.App.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Authentication
{
    // JWT bearer behavior, unit-tested with a self-signed (symmetric-key) token + matching
    // TokenValidationParameters — no live Entra tenant (ADR-0008 validation section). Drives the real
    // JwtBearerHandler so the pinned ValidateIssuer/ValidateAudience/ValidateLifetime parameters are
    // exercised, not a hand-rolled mock.
    [TestClass]
    public class JwtBearerSchemeTests
    {
        private const string Issuer = "https://login.microsoftonline.com/test-tenant/v2.0";
        private const string Audience = "api://comms-test";
        private static readonly byte[] SigningKeyBytes =
            Encoding.UTF8.GetBytes("a-test-signing-key-with-enough-length-for-hmac-sha256-256-bits!");

        [TestMethod]
        public async Task ValidToken_Succeeds()
        {
            var token = BuildToken(Issuer, Audience, DateTime.UtcNow.AddMinutes(5));
            var result = await EvaluateAsync(bearer: token, apiKeyHeader: null).ConfigureAwait(false);

            Assert.IsTrue(result.Succeeded, "A token matching issuer + audience + lifetime must authenticate.");
        }

        [TestMethod]
        public async Task WrongAudience_Fails()
        {
            var token = BuildToken(Issuer, "api://someone-else", DateTime.UtcNow.AddMinutes(5));
            var result = await EvaluateAsync(bearer: token, apiKeyHeader: null).ConfigureAwait(false);

            Assert.IsFalse(result.Succeeded, "A wrong audience must not authenticate.");
        }

        [TestMethod]
        public async Task WrongIssuer_Fails()
        {
            var token = BuildToken("https://evil/issuer/v2.0", Audience, DateTime.UtcNow.AddMinutes(5));
            var result = await EvaluateAsync(bearer: token, apiKeyHeader: null).ConfigureAwait(false);

            Assert.IsFalse(result.Succeeded, "A wrong issuer must not authenticate.");
        }

        [TestMethod]
        public async Task ExpiredToken_Fails()
        {
            var token = BuildToken(Issuer, Audience, DateTime.UtcNow.AddMinutes(-5));
            var result = await EvaluateAsync(bearer: token, apiKeyHeader: null).ConfigureAwait(false);

            Assert.IsFalse(result.Succeeded, "An expired token must not authenticate.");
        }

        [TestMethod]
        public async Task ApiKeyHeaderAlone_UnderBearerScheme_Fails()
        {
            // Mode=Entra means only the Bearer scheme is registered; an X-Comms-Api-Key with no bearer
            // token must not satisfy it.
            var result = await EvaluateAsync(bearer: null, apiKeyHeader: "the-configured-api-key")
                .ConfigureAwait(false);

            Assert.IsFalse(result.Succeeded, "An API key alone must not satisfy the Bearer scheme.");
        }

        private static string BuildToken(string issuer, string audience, DateTime expires)
        {
            var key = new SymmetricSecurityKey(SigningKeyBytes);
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
            var token = new JwtSecurityToken(
                issuer: issuer,
                audience: audience,
                claims: [new Claim(JwtRegisteredClaimNames.Sub, "test-app")],
                notBefore: DateTime.UtcNow.AddMinutes(-10),
                expires: expires,
                signingCredentials: creds);

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        private static async Task<AuthenticateResult> EvaluateAsync(string bearer, string apiKeyHeader)
        {
            var jwtOptions = new JwtBearerOptions
            {
                TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidIssuer = Issuer,
                    ValidAudience = Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(SigningKeyBytes),
                    ValidateIssuerSigningKey = true,
                },
            };

            var monitor = new StaticOptionsMonitor<JwtBearerOptions>(jwtOptions);
            var handler = new JwtBearerHandler(monitor, NullLoggerFactory.Instance, UrlEncoder.Default);

            var context = new DefaultHttpContext();
            if (bearer != null)
            {
                context.Request.Headers.Authorization = $"Bearer {bearer}";
            }

            if (apiKeyHeader != null)
            {
                context.Request.Headers[ApiKeyAuthenticationHandler.ApiKeyHeader] = apiKeyHeader;
            }

            var scheme = new AuthenticationScheme(
                JwtBearerDefaults.AuthenticationScheme,
                JwtBearerDefaults.AuthenticationScheme,
                typeof(JwtBearerHandler));

            await handler.InitializeAsync(scheme, context).ConfigureAwait(false);
            return await handler.AuthenticateAsync().ConfigureAwait(false);
        }

        private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
        {
            public T CurrentValue => value;

            public T Get(string name) => value;

            public IDisposable OnChange(Action<T, string> listener) => NullDisposable.Instance;

            private sealed class NullDisposable : IDisposable
            {
                public static readonly NullDisposable Instance = new();

                public void Dispose()
                {
                }
            }
        }
    }
}
