using Comms;
using Comms.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Comms.Tests;

public class ChannelFactoryTests
{
    [Fact]
    public void Get_UnknownChannel_ThrowsUnknownChannelException_NamingKey()
    {
        IChannelFactory factory = new ChannelFactory(
            new ServiceCollection().BuildServiceProvider());

        var ex = Assert.Throws<UnknownChannelException>(() => factory.Get("nope"));

        Assert.Equal("nope", ex.ChannelId);
        Assert.Contains("nope", ex.Message);
    }
}
