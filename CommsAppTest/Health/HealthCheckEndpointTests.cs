using System.Net;
using CommsApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Health
{
    [TestClass]
    public class HealthCheckEndpointTests
    {
        private const string LivePath = "/health/live";
        private const string ReadyPath = "/health/ready";

        [TestCleanup]
        public void ClearEnvironmentOverrides()
        {
            Environment.SetEnvironmentVariable("Comms__SigningKey", null);
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", null);
            Environment.SetEnvironmentVariable("Comms__Channels__test__Mode", null);
            Environment.SetEnvironmentVariable("Comms__Store", null);
            Environment.SetEnvironmentVariable("ConnectionStrings__CommsPending", null);
        }

        // Startup rebuilds its own ConfigurationRoot from appsettings.{Env}.json plus environment
        // variables (Startup.cs), so every required CommsSettings value is supplied via environment
        // variables here: appsettings.Development.json is gitignored/absent on CI, and the tracked
        // appsettings.json leaves DefaultChannel/SigningKey empty (both [Required]). This mirrors the
        // self-contained config pattern in GlobalExceptionHandlerTests.CreateFactory.
        private static WebApplicationFactory<Program> CreateFactory(string pendingConnectionStringOverride = null)
        {
            Environment.SetEnvironmentVariable(
                "Comms__SigningKey", "health-check-test-signing-key-0123456789");
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", "test");
            Environment.SetEnvironmentVariable("Comms__Channels__test__Mode", "Webhook");
            Environment.SetEnvironmentVariable("Comms__Store", "Sqlite");

            if (pendingConnectionStringOverride != null)
            {
                Environment.SetEnvironmentVariable(
                    "ConnectionStrings__CommsPending", pendingConnectionStringOverride);
            }

            return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
            });
        }

        [TestMethod]
        public async Task Live_AlwaysReturns200()
        {
            using var factory = CreateFactory();
            using var client = factory.CreateClient();

            var response = await client.GetAsync(LivePath).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
                $"The liveness probe must report healthy independent of dependencies; got {(int)response.StatusCode}.");

            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.AreEqual("Healthy", body,
                $"The default health writer reports the aggregate status as plain text; got '{body}'.");
        }

        [TestMethod]
        public async Task Ready_WhenStoreReachable_Returns200()
        {
            var reachablePath = Path.Combine(
                Path.GetTempPath(),
                "comms-health-reachable-" + Guid.NewGuid().ToString("N") + ".db");

            // WebApplicationFactory<Program> runs CreateHostBuilder but bypasses Program.Main's body,
            // where the durable store's SQLite file is normally created via EnsureCreated (Program.cs).
            // SQLite CanConnectAsync reports false when the file is absent, so the file must exist for
            // the reachable case to be representative; an empty file is a valid empty SQLite database.
            await File.WriteAllBytesAsync(reachablePath, []).ConfigureAwait(false);

            try
            {
                using var factory = CreateFactory(
                    pendingConnectionStringOverride: $"Data Source={reachablePath}");
                using var client = factory.CreateClient();

                var response = await client.GetAsync(ReadyPath).ConfigureAwait(false);

                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
                    $"Readiness must report healthy when the pending-store database is reachable; got {(int)response.StatusCode}.");

                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                Assert.AreEqual("Healthy", body,
                    $"A reachable pending store must aggregate to Healthy; got '{body}'.");
            }
            finally
            {
                File.Delete(reachablePath);
            }
        }

        [TestMethod]
        public async Task Ready_WhenStoreInMemory_Returns200()
        {
            // InMemory is the default store and registers no PendingRequestContext, so readiness
            // must use a trivial always-healthy check rather than AddDbContextCheck (which would
            // otherwise report Unhealthy against an unregistered context).
            Environment.SetEnvironmentVariable(
                "Comms__SigningKey", "health-check-test-signing-key-0123456789");
            Environment.SetEnvironmentVariable("Comms__DefaultChannel", "test");
            Environment.SetEnvironmentVariable("Comms__Channels__test__Mode", "Webhook");
            Environment.SetEnvironmentVariable("Comms__Store", "InMemory");

            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
            });
            using var client = factory.CreateClient();

            var response = await client.GetAsync(ReadyPath).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
                $"The in-memory store is always reachable, so readiness must report healthy; got {(int)response.StatusCode}.");

            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.AreEqual("Healthy", body,
                $"An in-memory pending store must aggregate to Healthy; got '{body}'.");
        }

        [TestMethod]
        public async Task Ready_WhenStoreUnreachable_Returns503()
        {
            var unwritablePath = Path.Combine(
                Path.GetTempPath(),
                "comms-health-no-such-dir-" + Guid.NewGuid().ToString("N"),
                "pending.db");
            var brokenConnectionString = $"Data Source={unwritablePath}";

            using var factory = CreateFactory(pendingConnectionStringOverride: brokenConnectionString);
            using var client = factory.CreateClient();

            var response = await client.GetAsync(ReadyPath).ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode,
                $"Readiness must report 503 when the pending-store database cannot be opened; got {(int)response.StatusCode}.");

            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.AreEqual("Unhealthy", body,
                $"An unreachable pending store must aggregate to Unhealthy; got '{body}'.");
        }
    }
}
