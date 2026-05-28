using Comms.App.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Comms.Tests.Comms
{
    [TestClass]
    public class CommsSettingsValidationTests
    {
        private static async Task<OptionsValidationException> StartAndCaptureFailureAsync(
            Dictionary<string, string> values)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

            using var host = Host.CreateDefaultBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IConfiguration>(config);
                    services.AddConfigurations(config);
                })
                .Build();

            return await Assert.ThrowsExactlyAsync<OptionsValidationException>(
                async () => await host.StartAsync().ConfigureAwait(false)).ConfigureAwait(false);
        }

        [TestMethod]
        public async Task MissingDefaultChannel_FailsOnStart_AndNamesField()
        {
            var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string>
            {
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "Bot",
            }).ConfigureAwait(false);

            StringAssert.Contains(ex.Message, "DefaultChannel",
                $"Validation failure should name DefaultChannel; got '{ex.Message}'.");
        }

        [TestMethod]
        public async Task DefaultChannelNotInChannels_FailsCrossFieldValidation()
        {
            var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "slack",
                ["Comms:SigningKey"] = "secret",
                ["Comms:Channels:telegram:Mode"] = "Bot",
            }).ConfigureAwait(false);

            StringAssert.Contains(ex.Message, "slack",
                $"Cross-field failure should name the missing channel; got '{ex.Message}'.");
            StringAssert.Contains(ex.Message, "Channels",
                $"Cross-field failure should reference Channels; got '{ex.Message}'.");
        }

        [TestMethod]
        public async Task MissingSigningKey_FailsOnStart_AndNamesField()
        {
            var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string>
            {
                ["Comms:DefaultChannel"] = "telegram",
                ["Comms:Channels:telegram:Mode"] = "Bot",
            }).ConfigureAwait(false);

            StringAssert.Contains(ex.Message, "SigningKey",
                $"Validation failure should name SigningKey; got '{ex.Message}'.");
        }
    }
}
