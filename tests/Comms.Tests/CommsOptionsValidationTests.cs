using Comms;
using Comms.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Comms.Tests;

public class CommsOptionsValidationTests
{
    private static async Task<OptionsValidationException> StartAndCaptureFailureAsync(
        Dictionary<string, string?> values)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices(services => services.AddComms(config))
            .Build();

        return await Assert.ThrowsAsync<OptionsValidationException>(
            async () => await host.StartAsync());
    }

    [Fact]
    public async Task MissingDefaultChannel_FailsOnStart_AndNamesField()
    {
        var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string?>
        {
            ["Comms:SigningKey"] = "secret",
            ["Comms:Channels:telegram:Mode"] = "Bot",
        });

        Assert.Contains("DefaultChannel", ex.Message);
    }

    [Fact]
    public async Task DefaultChannelNotInChannels_FailsCrossFieldValidation()
    {
        var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string?>
        {
            ["Comms:DefaultChannel"] = "slack",
            ["Comms:SigningKey"] = "secret",
            ["Comms:Channels:telegram:Mode"] = "Bot",
        });

        Assert.Contains("slack", ex.Message);
        Assert.Contains("Channels", ex.Message);
    }

    [Fact]
    public async Task MissingSigningKey_FailsOnStart_AndNamesField()
    {
        var ex = await StartAndCaptureFailureAsync(new Dictionary<string, string?>
        {
            ["Comms:DefaultChannel"] = "telegram",
            ["Comms:Channels:telegram:Mode"] = "Bot",
        });

        Assert.Contains("SigningKey", ex.Message);
    }
}
