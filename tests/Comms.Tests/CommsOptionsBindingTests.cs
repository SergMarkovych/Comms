using Comms;
using Comms.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Comms.Tests;

public class CommsOptionsBindingTests
{
    private static IConfiguration BuildConfig(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void ValidConfig_BindsCommsOptions_WithExpectedValues()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Comms:DefaultChannel"] = "telegram",
            ["Comms:SigningKey"] = "secret",
            ["Comms:InboundOwner"] = "SharedService",
            ["Comms:Store"] = "InMemory",
            ["Comms:Channels:telegram:Mode"] = "Bot",
            ["Comms:Channels:telegram:Settings:Token"] = "abc",
            ["Comms:Requests:DefaultTimeout"] = "00:10:00",
            ["Comms:Requests:DefaultOnTimeout"] = "Approve",
            ["Comms:Requests:Policies:risky:Timeout"] = "00:00:30",
            ["Comms:Requests:Policies:risky:OnTimeout"] = "Reject",
        });

        var provider = new ServiceCollection()
            .AddComms(config)
            .BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<CommsOptions>>().Value;

        Assert.Equal("telegram", options.DefaultChannel);
        Assert.Equal(InboundOwner.SharedService, options.InboundOwner);
        Assert.Equal(StoreKind.InMemory, options.Store);
        Assert.True(options.Channels.ContainsKey("telegram"));
        Assert.Equal("Bot", options.Channels["telegram"].Mode);
        Assert.Equal("abc", options.Channels["telegram"].Settings["Token"]);
        Assert.Equal(TimeSpan.FromMinutes(10), options.Requests.DefaultTimeout);
        Assert.Equal(OnTimeout.Approve, options.Requests.DefaultOnTimeout);
        Assert.True(options.Requests.Policies.ContainsKey("risky"));
        Assert.Equal(TimeSpan.FromSeconds(30), options.Requests.Policies["risky"].Timeout);
        Assert.Equal(OnTimeout.Reject, options.Requests.Policies["risky"].OnTimeout);
    }

    [Fact]
    public void DefaultsApply_WhenOptionalFieldsOmitted()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Comms:DefaultChannel"] = "telegram",
            ["Comms:SigningKey"] = "secret",
            ["Comms:Channels:telegram:Mode"] = "Bot",
        });

        var provider = new ServiceCollection()
            .AddComms(config)
            .BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<CommsOptions>>().Value;

        Assert.Equal(InboundOwner.InProcess, options.InboundOwner);
        Assert.Equal(StoreKind.Sqlite, options.Store);
        Assert.Equal(OnTimeout.Reject, options.Requests.DefaultOnTimeout);
        Assert.Equal(TimeSpan.FromMinutes(5), options.Requests.DefaultTimeout);
    }
}
