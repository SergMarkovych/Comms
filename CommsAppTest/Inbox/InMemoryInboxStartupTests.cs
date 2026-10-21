using Comms.Tests.TestSupport;
using CommsApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Inbox
{
    // AB#841: proves the real Startup wiring passes the host environment to the inbox registration,
    // so a Production host configured with Store=InMemory refuses to start.
    [TestClass]
    public class InMemoryInboxStartupTests
    {
        [TestCleanup]
        public void ClearEnvironmentOverrides()
        {
            Environment.SetEnvironmentVariable("Comms__Store", null);
            Environment.SetEnvironmentVariable("Comms__SigningKey", null);
            TestChannelConfig.Clear();
        }

        [TestMethod]
        public void ProductionHost_WithInMemoryStore_FailsToStart()
        {
            Environment.SetEnvironmentVariable(
                "Comms__SigningKey", "inmemory-inbox-startup-test-signing-key-0123456789");
            TestChannelConfig.SetValidWebhookDefaultChannel();
            TestChannelConfig.CompleteProductionTelegramChannel();
            Environment.SetEnvironmentVariable("Comms__Store", "InMemory");

            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
            });

            var ex = Assert.Throws<Exception>(() => factory.CreateClient());

            var messages = Flatten(ex).Select(e => e.Message).ToList();
            Assert.IsTrue(
                messages.Exists(m => m.Contains("Comms:Store", StringComparison.Ordinal)
                    && m.Contains("InMemory", StringComparison.Ordinal)),
                $"Startup must fail naming Comms:Store=InMemory; got: {string.Join(" | ", messages)}");
        }

        private static IEnumerable<Exception> Flatten(Exception ex)
        {
            for (var current = ex; current != null; current = current.InnerException)
            {
                yield return current;
            }
        }
    }
}
