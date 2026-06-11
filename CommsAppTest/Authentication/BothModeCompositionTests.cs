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
    // Mode=Both composition (ADR-0008 migration window): under a fallback policy listing both schemes,
    // a request is authorized if EITHER scheme authenticates. The ApiKey handler returns NoResult (not
    // Fail) on a missing header so Bearer still gets a chance. This drives both real handlers over one
    // context and asserts the OR semantics for all four credential combinations; neither ⇒ no success.
    [TestClass]
    public class BothModeCompositionTests
    {
        private const string ConfiguredKey = "the-configured-api-key";
        private const string Issuer = "https://login.microsoftonline.com/test-tenant/v2.0";
        private const string Audience = "api://comms-test";
        private static readonly byte[] SigningKeyBytes =
            Encoding.UTF8.GetBytes("a-test-signing-key-with-enough-length-for-hmac-sha256-256-bits!");

        [TestMethod]
        public async Task ValidApiKey_NoBearer_Authorized()
        {
            var authorized = await EvaluateAsync(apiKey: ConfiguredKey, bearer: null).ConfigureAwait(false);
            Assert.IsTrue(authorized, "A valid API key alone must authorize under Mode=Both.");
        }

        [TestMethod]
        public async Task ValidBearer_NoApiKey_Authorized()
        {
            var token = BuildToken(Issuer, Audience, DateTime.UtcNow.AddMinutes(5));
            var authorized = await EvaluateAsync(apiKey: null, bearer: token).ConfigureAwait(false);
            Assert.IsTrue(authorized, "A valid bearer token alone must authorize under Mode=Both.");
        }

        [TestMethod]
        public async Task NeitherCredential_NotAuthorized()
        {
            var authorized = await EvaluateAsync(apiKey: null, bearer: null).ConfigureAwait(false);
            Assert.IsFalse(authorized, "Neither credential must NOT authorize under Mode=Both.");
        }

        [TestMethod]
        public async Task WrongApiKey_WrongBearer_NotAuthorized()
        {
            var expired = BuildToken(Issuer, Audience, DateTime.UtcNow.AddMinutes(-5));
            var authorized = await EvaluateAsync(apiKey: "wrong", bearer: expired).ConfigureAwait(false);
            Assert.IsFalse(authorized, "Two invalid credentials must NOT authorize.");
        }

        private static async Task<bool> EvaluateAsync(string apiKey, string bearer)
        {
            var context = new DefaultHttpContext();
            if (apiKey != null)
            {
                context.Request.Headers[ApiKeyAuthenticationHandler.ApiKeyHeader] = apiKey;
            }

            if (bearer != null)
            {
                context.Request.Headers.Authorization = $"Bearer {bearer}";
            }

            var apiKeyResult = await RunApiKeyHandlerAsync(context).ConfigureAwait(false);
            var bearerResult = await RunBearerHandlerAsync(context).ConfigureAwait(false);

            return apiKeyResult.Succeeded || bearerResult.Succeeded;
        }

        private static async Task<AuthenticateResult> RunApiKeyHandlerAsync(HttpContext context)
        {
            var options = new ApiKeyAuthenticationSchemeOptions
            {
                ConfiguredApiKey = ConfiguredKey,
                DevOpenWhenUnconfigured = false,
            };
            var handler = new ApiKeyAuthenticationHandler(
                new StaticOptionsMonitor<ApiKeyAuthenticationSchemeOptions>(options),
                NullLoggerFactory.Instance,
                UrlEncoder.Default);

            var scheme = new AuthenticationScheme(
                ApiKeyAuthenticationHandler.SchemeName,
                ApiKeyAuthenticationHandler.SchemeName,
                typeof(ApiKeyAuthenticationHandler));

            await handler.InitializeAsync(scheme, context).ConfigureAwait(false);
            return await handler.AuthenticateAsync().ConfigureAwait(false);
        }

        private static async Task<AuthenticateResult> RunBearerHandlerAsync(HttpContext context)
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
            var handler = new JwtBearerHandler(
                new StaticOptionsMonitor<JwtBearerOptions>(jwtOptions),
                NullLoggerFactory.Instance,
                UrlEncoder.Default);

            var scheme = new AuthenticationScheme(
                JwtBearerDefaults.AuthenticationScheme,
                JwtBearerDefaults.AuthenticationScheme,
                typeof(JwtBearerHandler));

            await handler.InitializeAsync(scheme, context).ConfigureAwait(false);
            return await handler.AuthenticateAsync().ConfigureAwait(false);
        }

        private static string BuildToken(string issuer, string audience, DateTime expires)
        {
            var creds = new SigningCredentials(
                new SymmetricSecurityKey(SigningKeyBytes), SecurityAlgorithms.HmacSha256);
            var token = new JwtSecurityToken(
                issuer: issuer,
                audience: audience,
                claims: [new Claim(JwtRegisteredClaimNames.Sub, "test-app")],
                notBefore: DateTime.UtcNow.AddMinutes(-10),
                expires: expires,
                signingCredentials: creds);

            return new JwtSecurityTokenHandler().WriteToken(token);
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
