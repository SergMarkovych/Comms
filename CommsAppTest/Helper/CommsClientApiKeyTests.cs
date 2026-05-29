using System.Collections.Generic;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Comms.Helper;
using Comms.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Helper
{
    // Proves the typed client attaches the opt-in X-Comms-Api-Key header through the REAL AddCommsClient
    // DI path (not a hand-built HttpClient), with a stub primary handler capturing the outgoing header.
    [TestClass]
    public class CommsClientApiKeyTests
    {
        private const string ApiKeyHeader = "X-Comms-Api-Key";
        private const string BaseAddress = "https://comms.test/";

        [TestMethod]
        public async Task NotifyAsync_ApiKeyConfigured_SendsApiKeyHeader()
        {
            string capturedKey = null;
            var client = BuildClient(apiKey: "client-side-key", onRequest: req =>
                capturedKey = req.Headers.TryGetValues(ApiKeyHeader, out var values)
                    ? string.Join(",", values)
                    : null);

            await client.NotifyAsync(new NotifyMessage { Text = "hi", ChannelId = "telegram" }, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.AreEqual("client-side-key", capturedKey,
                "A configured ApiKey must ride on every request as X-Comms-Api-Key.");
        }

        [TestMethod]
        public async Task NotifyAsync_NoApiKeyConfigured_OmitsApiKeyHeader()
        {
            var headerPresent = true;
            var client = BuildClient(apiKey: string.Empty, onRequest: req =>
                headerPresent = req.Headers.Contains(ApiKeyHeader));

            await client.NotifyAsync(new NotifyMessage { Text = "hi", ChannelId = "telegram" }, CancellationToken.None)
                .ConfigureAwait(false);

            Assert.IsFalse(headerPresent,
                "With no ApiKey configured the client must send no X-Comms-Api-Key header (back-compat).");
        }

        private static ICommsClient BuildClient(string apiKey, Action<HttpRequestMessage> onRequest)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string>
                {
                    [$"{CommsClientOptions.SectionName}:BaseAddress"] = BaseAddress,
                    [$"{CommsClientOptions.SectionName}:ApiKey"] = apiKey,
                })
                .Build();

            var services = new ServiceCollection();
            services.AddCommsClient(configuration);

            // Swap the primary handler so requests are observed instead of sent over the wire. This keeps
            // the AddCommsClient header wiring (DefaultRequestHeaders) under test.
            services.AddHttpClient<ICommsClient, CommsClient>()
                .ConfigurePrimaryHttpMessageHandler(() => new CapturingHandler(onRequest));

            var provider = services.BuildServiceProvider();
            return provider.GetRequiredService<ICommsClient>();
        }

        private sealed class CapturingHandler(Action<HttpRequestMessage> onRequest) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                onRequest(request);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
            }
        }
    }
}
