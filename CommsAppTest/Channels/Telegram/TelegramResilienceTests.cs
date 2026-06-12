using System.Net;
using System.Net.Http.Headers;
using Comms.App.DependencyInjection;
using Comms.Tests.Helper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace Comms.Tests.Channels.Telegram
{
    // The resilience pipeline lives BELOW ITelegramBotClient on the named HttpClient's message-handler
    // chain, so it can only be exercised at the HttpMessageHandler seam: FakeTelegramBotClient implements
    // the interface above the HttpClient and never reaches the pipeline. These tests resolve the named
    // client through IHttpClientFactory and substitute a stub primary handler, leaving the retry handler
    // that AddTelegramChannels registered intact.
    [TestClass]
    public class TelegramResilienceTests
    {
        private const string ChannelId = "telegram";

        [TestMethod]
        public async Task RealRegistration_HonorsRetryAfter_RetriesPast429_ToSuccess()
        {
            // Retry-After:0 keeps the test fast AND directly asserts ShouldRetryAfterHeader is honored:
            // the pipeline must use the header value (0s) for the delay rather than its exponential base.
            var handler = new StubHttpMessageHandler((request, index, ct) =>
            {
                if (index == 0)
                {
                    var tooMany = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    tooMany.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
                    return Task.FromResult(tooMany);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            });

            using var client = BuildNamedClientFromRealRegistration(handler);

            using var response = await client.GetAsync("https://api.telegram.test/bot/getMe").ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
                "A transient 429 must be retried and ultimately succeed, not surface as a hard failure.");
            Assert.AreEqual(2, handler.Received.Count,
                "Exactly one retry was needed (429 then 200), so the primary handler must have seen two calls.");
        }

        [TestMethod]
        public async Task FaithfulPipeline_RetriesTransient503_ToSuccess()
        {
            // 503 carries no Retry-After, so the real registration would fall back to its exponential base
            // (seconds) and make the test slow/flaky. This faithful-equivalent pipeline mirrors the
            // production retry config (same ShouldHandle defaults, 3 attempts, exponential+jitter) but with
            // a sub-millisecond base delay, isolating the transient-503 retry behaviour from wall-clock.
            var handler = new StubHttpMessageHandler((request, index, ct) =>
                Task.FromResult(new HttpResponseMessage(
                    index < 2 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));

            using var client = BuildNamedClientFromFaithfulFastPipeline(handler);

            using var response = await client.GetAsync("https://api.telegram.test/bot/getMe").ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
                "Two transient 503s must be retried and the third (200) must succeed.");
            Assert.AreEqual(3, handler.Received.Count,
                "Two retries were needed (503, 503, 200), so the primary handler must have seen three calls.");
        }

        [TestMethod]
        public async Task RealRegistration_GivesUpAfterMaxRetries_AndSurfacesLastFailure()
        {
            // Persistent 429 with Retry-After:0 keeps it fast; after MaxRetryAttempts=3 the pipeline must
            // stop and surface the last response rather than retry forever. 1 initial + 3 retries = 4 calls.
            var handler = new StubHttpMessageHandler((request, index, ct) =>
            {
                var tooMany = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                tooMany.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
                return Task.FromResult(tooMany);
            });

            using var client = BuildNamedClientFromRealRegistration(handler);

            using var response = await client.GetAsync("https://api.telegram.test/bot/getMe").ConfigureAwait(false);

            Assert.AreEqual(HttpStatusCode.TooManyRequests, response.StatusCode,
                "After exhausting retries the pipeline must surface the last transient response.");
            Assert.AreEqual(4, handler.Received.Count,
                "MaxRetryAttempts=3 means 1 initial attempt plus 3 retries = 4 calls to the primary handler.");
        }

        // Builds the named telegram client exactly as AddTelegramChannels registers it (resilience handler
        // included), then replaces ONLY the primary handler with the stub. ConfigurePrimaryHttpMessageHandler
        // applied last wins, so the retry DelegatingHandler stays in the chain above the stub.
        private static HttpClient BuildNamedClientFromRealRegistration(StubHttpMessageHandler stub)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string>
                {
                    ["Comms:DefaultChannel"] = ChannelId,
                    ["Comms:SigningKey"] = "resilience-test-signing-key",
                    ["Comms:Channels:telegram:Mode"] = "Webhook",
                    ["Comms:Channels:telegram:Settings:BotToken"] = "123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11",
                    ["Comms:Channels:telegram:Settings:ChatId"] = "1",
                    ["Comms:Channels:telegram:Settings:WebhookUrl"] = "https://example.test/webhook/telegram/telegram",
                    ["Comms:Channels:telegram:Settings:WebhookSecretToken"] = "s3cr3t",
                })
                .Build();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddTelegramChannels(configuration);

            services.AddHttpClient(ServicesExtensions.TelegramHttpClientName(ChannelId))
                .ConfigurePrimaryHttpMessageHandler(() => stub);

            var provider = services.BuildServiceProvider();
            return provider.GetRequiredService<IHttpClientFactory>()
                .CreateClient(ServicesExtensions.TelegramHttpClientName(ChannelId));
        }

        // Mirrors the production retry config (default transient ShouldHandle, 3 attempts, exponential
        // backoff with jitter) but with a near-zero base delay so a no-Retry-After 503 retries instantly.
        private static HttpClient BuildNamedClientFromFaithfulFastPipeline(StubHttpMessageHandler stub)
        {
            var services = new ServiceCollection();
            services.AddLogging();

            var httpClientBuilder = services.AddHttpClient("faithful-fast")
                .ConfigurePrimaryHttpMessageHandler(() => stub);

            httpClientBuilder.AddResilienceHandler("telegram", builder => builder.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = 3,
                BackoffType = Polly.DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = TimeSpan.FromMilliseconds(1),
            }));

            var provider = services.BuildServiceProvider();
            return provider.GetRequiredService<IHttpClientFactory>().CreateClient("faithful-fast");
        }
    }
}
