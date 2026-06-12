using System.Net.Http.Json;
using Comms.App.Exceptions;
using CommsApp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Middleware
{
    [TestClass]
    public class CorrelationIdMiddlewareTests
    {
        private const string HeaderName = "X-Correlation-ID";
        private const string HealthLivePath = "/health/live";
        private const string GenericThrowPath = "/__test/throw-generic";

        [TestCleanup]
        public void ClearEnvironmentOverrides()
        {
            Environment.SetEnvironmentVariable("Comms__SigningKey", null);
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Mode", null);
        }

        // Mirrors GlobalExceptionHandlerTests/HealthCheckEndpointTests: Startup rebuilds its own
        // ConfigurationRoot from environment variables, so every required CommsSettings value is supplied
        // here rather than relying on a per-environment appsettings file absent on CI.
        private static WebApplicationFactory<Program> CreateFactory(bool withThrowingEndpoint = false)
        {
            Environment.SetEnvironmentVariable(
                "Comms__SigningKey", "correlation-id-test-signing-key-0123456789");
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", "test");
            Environment.SetEnvironmentVariable("Comms__Channels__test__Mode", "Webhook");

            return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");

                if (withThrowingEndpoint)
                {
                    builder.ConfigureServices(services =>
                    {
                        services.AddSingleton<IStartupFilter, ThrowingEndpointStartupFilter>();
                    });
                }
            });
        }

        [TestMethod]
        public async Task SuppliedCorrelationId_IsEchoedInResponseHeader()
        {
            const string supplied = "client-correlation-abc-123";

            using var factory = CreateFactory();
            using var client = factory.CreateClient();

            using var request = new HttpRequestMessage(HttpMethod.Get, HealthLivePath);
            request.Headers.Add(HeaderName, supplied);

            var response = await client.SendAsync(request).ConfigureAwait(false);

            Assert.IsTrue(response.Headers.TryGetValues(HeaderName, out var values),
                "The response must carry an X-Correlation-ID header.");
            Assert.AreEqual(supplied, values!.Single(),
                "A valid supplied correlation id must be echoed verbatim in the response header.");
        }

        [TestMethod]
        public async Task NoCorrelationIdSupplied_ResponseStillCarriesNonEmptyCorrelationId()
        {
            using var factory = CreateFactory();
            using var client = factory.CreateClient();

            var response = await client.GetAsync(HealthLivePath).ConfigureAwait(false);

            Assert.IsTrue(response.Headers.TryGetValues(HeaderName, out var values),
                "The response must carry an X-Correlation-ID header even with no supplied value.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(values!.Single()),
                "The framework-generated correlation id echoed back must be non-empty.");
        }

        [TestMethod]
        public async Task SuppliedCorrelationId_SurvivesExceptionPath_InResponseHeader()
        {
            const string supplied = "end-to-end-correlation-xyz-789";

            using var factory = CreateFactory(withThrowingEndpoint: true);
            using var client = factory.CreateClient();

            using var request = new HttpRequestMessage(HttpMethod.Get, GenericThrowPath);
            request.Headers.Add(HeaderName, supplied);

            var response = await client.SendAsync(request).ConfigureAwait(false);

            // The correlation contract is the X-Correlation-ID header: it must survive the exception path.
            Assert.IsTrue(response.Headers.TryGetValues(HeaderName, out var values),
                "The error response must still carry an X-Correlation-ID header.");
            Assert.AreEqual(supplied, values!.Single(),
                "The supplied correlation id must survive the exception path in the response header.");

            // The problem-body traceId is the framework's W3C trace-id (for distributed-trace stitching),
            // not the correlation id — assert only that it is present and non-empty.
            var problem = await response.Content
                .ReadFromJsonAsync<ProblemDetailsResponse>().ConfigureAwait(false);

            Assert.IsNotNull(problem, "The error body must deserialize as a ProblemDetails document.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(problem.TraceId),
                "The problem+json body must still carry a non-empty (W3C) traceId.");
        }

        [TestMethod]
        public async Task MaliciousCorrelationId_IsIgnored_FrameworkIdUsedInstead()
        {
            // CRLF injection plus an over-length payload: the middleware must reject it and keep the
            // framework-generated TraceIdentifier, so the echoed header is neither the injected value.
            var malicious = "evil\r\nInjected-Header: pwned" + new string('a', 200);

            using var factory = CreateFactory();
            using var client = factory.CreateClient();

            using var request = new HttpRequestMessage(HttpMethod.Get, HealthLivePath);
            request.Headers.TryAddWithoutValidation(HeaderName, malicious);

            var response = await client.SendAsync(request).ConfigureAwait(false);

            Assert.IsTrue(response.Headers.TryGetValues(HeaderName, out var values),
                "The response must still carry an X-Correlation-ID header.");
            var echoed = values!.Single();
            Assert.AreNotEqual(malicious, echoed,
                "A malicious supplied correlation id must be ignored, not echoed back.");
            Assert.IsFalse(echoed.Contains('\r') || echoed.Contains('\n'),
                "The echoed correlation id must contain no CR/LF (header-injection defense).");
            Assert.IsFalse(string.IsNullOrWhiteSpace(echoed),
                "A non-empty framework-generated correlation id must be used instead.");
        }

        [TestMethod]
        public async Task NonAsciiCorrelationId_IsIgnored_NoLineSeparatorEchoed()
        {
            // U+2028 (line separator) and U+200B (zero-width space) pass char.IsControl but some log
            // viewers render U+2028/U+2029 as line breaks — a residual log-forging gap. The printable-ASCII
            // allow-list must reject them, so the echoed header is the framework id, not the supplied value.
            const string forged = "safe\u2028forged";
            const string zeroWidth = "safe\u200bforged";

            foreach (var supplied in new[] { forged, zeroWidth })
            {
                using var factory = CreateFactory();
                using var client = factory.CreateClient();

                using var request = new HttpRequestMessage(HttpMethod.Get, HealthLivePath);
                request.Headers.TryAddWithoutValidation(HeaderName, supplied);

                var response = await client.SendAsync(request).ConfigureAwait(false);

                Assert.IsTrue(response.Headers.TryGetValues(HeaderName, out var values),
                    "The response must still carry an X-Correlation-ID header.");
                var echoed = values!.Single();
                Assert.AreNotEqual(supplied, echoed,
                    "A non-ASCII supplied correlation id must be ignored, not echoed back.");
                Assert.IsFalse(echoed.Contains('\u2028') || echoed.Contains('\u2029'),
                    "The echoed correlation id must contain no Unicode line/paragraph separators.");
                Assert.IsFalse(echoed.Contains('\u200b'),
                    "The echoed correlation id must contain no zero-width/format characters.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(echoed),
                    "A non-empty framework-generated correlation id must be used instead.");
            }
        }

        private sealed class ThrowingEndpointStartupFilter : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
            {
                return app =>
                {
                    next(app);

                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapGet(GenericThrowPath, _ =>
                            throw new InvalidOperationException("boom from a test-only endpoint"))
                            .AllowAnonymous();
                    });
                };
            }
        }

        private sealed class ProblemDetailsResponse
        {
            public int Status { get; set; }

            public string TraceId { get; set; }
        }
    }
}
