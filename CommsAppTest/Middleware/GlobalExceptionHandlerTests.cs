using System.Net;
using System.Net.Http.Json;
using Comms.App.Exceptions;
using Comms.Tests.TestSupport;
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
    public class GlobalExceptionHandlerTests
    {
        private const string GenericThrowPath = "/__test/throw-generic";
        private const string UnknownChannelThrowPath = "/__test/throw-unknown-channel";
        private const string UpstreamTimeoutThrowPath = "/__test/throw-upstream-timeout";

        [TestCleanup]
        public void ClearEnvironmentOverrides()
        {
            TestChannelConfig.Clear();
        }

        // Startup rebuilds its own ConfigurationRoot from appsettings.{Env}.json plus environment
        // variables (Startup.cs), so a host-level ConfigureAppConfiguration override is ignored.
        // Environment variables are the only override Startup honours, so every required CommsSettings
        // value is supplied here rather than relying on a per-environment appsettings file: the
        // Development override (appsettings.Development.json) is gitignored and absent on CI, and the
        // tracked appsettings.json leaves DefaultChannel/SigningKey empty (both [Required]). The "test"
        // channel carries complete Webhook settings so CommsSettingsValidator registers it; an
        // incomplete channel now fails the host build (AB#522).
        private static WebApplicationFactory<Program> CreateFactory(string environment = "Development")
        {
            Environment.SetEnvironmentVariable(
                "Comms__SigningKey", "exception-handler-test-signing-key-0123456789");
            TestChannelConfig.SetValidWebhookDefaultChannel();

            // The Production environment loads appsettings.Production.json, which ships a "telegram"
            // channel with empty Settings (deploy-time placeholder). The all-channel validator (AB#522)
            // rejects it, so complete it here to mirror deploy-time secret injection.
            if (environment == "Production")
            {
                TestChannelConfig.CompleteProductionTelegramChannel();
            }

            return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(environment);

                builder.ConfigureServices(services =>
                {
                    services.AddSingleton<IStartupFilter, ThrowingEndpointStartupFilter>();
                });
            });
        }

        [TestMethod]
        public async Task UnhandledGenericException_Returns500_ProblemJson()
        {
            using var factory = CreateFactory();
            using var client = factory.CreateClient();

            var response = await client.GetAsync(GenericThrowPath).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.InternalServerError, response.StatusCode,
                $"An unhandled generic exception must surface as 500; got {(int)response.StatusCode}.");
            Assert.AreEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType,
                "A 500 from the handler must carry the RFC7807 problem+json content type.");

            var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsResponse>().ConfigureAwait(false);
            Assert.IsNotNull(problem, "The 500 body must deserialize as a ProblemDetails document.");
            Assert.AreEqual(500, problem.Status,
                $"The ProblemDetails status must be 500; got {problem.Status}.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(problem.Title),
                "The ProblemDetails must carry a non-empty title.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(problem.Type),
                "The ProblemDetails must carry a type URI.");
        }

        [TestMethod]
        public async Task UnknownChannelException_Returns400_ProblemJson()
        {
            using var factory = CreateFactory();
            using var client = factory.CreateClient();

            var response = await client.GetAsync(UnknownChannelThrowPath).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
                $"An UnknownChannelException must map to 400; got {(int)response.StatusCode}.");
            Assert.AreEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType,
                "A 400 from the handler must carry the RFC7807 problem+json content type.");

            var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsResponse>().ConfigureAwait(false);
            Assert.IsNotNull(problem, "The 400 body must deserialize as a ProblemDetails document.");
            Assert.AreEqual(400, problem.Status,
                $"The ProblemDetails status must be 400; got {problem.Status}.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(problem.Title),
                "The ProblemDetails must carry a non-empty title.");
        }

        [TestMethod]
        public async Task UnhandledException_InProduction_DoesNotLeakDetailOrStack()
        {
            using var factory = CreateFactory(environment: "Production");
            using var client = factory.CreateClient();

            var response = await client.GetAsync(GenericThrowPath).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.InternalServerError, response.StatusCode,
                $"An unhandled generic exception must surface as 500 in Production; got {(int)response.StatusCode}.");

            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.IsFalse(body.Contains("boom from a test-only endpoint"),
                "Production must not leak the raw exception message to the client.");

            using var document = System.Text.Json.JsonDocument.Parse(body);
            var root = document.RootElement;
            Assert.IsFalse(root.TryGetProperty("detail", out _),
                "Production must not include a detail property in the problem body.");
            Assert.IsFalse(root.TryGetProperty("stack", out _),
                "Production must not include a stack extension in the problem body.");
            Assert.IsTrue(root.TryGetProperty("traceId", out _),
                "Production should include a traceId correlation field supplied by the framework writer.");

            var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsResponse>().ConfigureAwait(false);
            Assert.IsNotNull(problem, "The Production 500 body must still be a ProblemDetails document.");
            Assert.IsTrue(string.IsNullOrEmpty(problem.Detail),
                "Production must not populate ProblemDetails.Detail with the internal message.");
            Assert.AreEqual(500, problem.Status,
                $"The Production ProblemDetails status must be 500; got {problem.Status}.");
        }

        [TestMethod]
        public async Task NonAbortOperationCanceled_Returns504_ProblemJson()
        {
            using var factory = CreateFactory();
            using var client = factory.CreateClient();

            // The endpoint throws TaskCanceledException without the request's own abort token being
            // signalled — the internal/upstream-timeout shape (e.g. an HttpClient timeout). A genuine
            // client abort is short-circuited by the framework before the handler, so this path is the
            // one the 504 mapping exists for.
            var response = await client.GetAsync(UpstreamTimeoutThrowPath).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.GatewayTimeout, response.StatusCode,
                $"A non-abort OperationCanceledException must map to 504; got {(int)response.StatusCode}.");
            Assert.AreEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType,
                "A 504 from the handler must carry the RFC7807 problem+json content type.");

            var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsResponse>().ConfigureAwait(false);
            Assert.IsNotNull(problem, "The 504 body must deserialize as a ProblemDetails document.");
            Assert.AreEqual(504, problem.Status,
                $"The ProblemDetails status must be 504; got {problem.Status}.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(problem.Title),
                "The ProblemDetails must carry a non-empty title.");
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

                        endpoints.MapGet(UnknownChannelThrowPath, _ =>
                            throw new UnknownChannelException("no-such-channel"))
                            .AllowAnonymous();

                        // Throw a cancellation that is NOT tied to the request's RequestAborted token,
                        // standing in for an internal/HttpClient timeout (TaskCanceledException : OCE).
                        endpoints.MapGet(UpstreamTimeoutThrowPath, _ =>
                            throw new TaskCanceledException("upstream timed out"))
                            .AllowAnonymous();
                    });
                };
            }
        }

        private sealed class ProblemDetailsResponse
        {
            public string Type { get; set; }

            public string Title { get; set; }

            public int Status { get; set; }

            public string Detail { get; set; }
        }
    }
}
