using Comms.App.Abstractions;
using Comms.App.Exceptions;
using Comms.App.Factories;
using Microsoft.Extensions.DependencyInjection;

namespace Comms.Tests.Comms
{
    [TestClass]
    public class ForumTopicFactoryTests
    {
        [TestMethod]
        public void Get_UnknownChannel_ThrowsUnknownChannelException_NamingKey()
        {
            IForumTopicFactory factory = new ForumTopicFactory(
                new ServiceCollection().BuildServiceProvider());

            var ex = Assert.ThrowsExactly<UnknownChannelException>(() => factory.Get("nope"));

            Assert.AreEqual("nope", ex.ChannelId,
                $"Exception should carry the requested channel id; got '{ex.ChannelId}'.");
            StringAssert.Contains(ex.Message, "nope",
                $"Exception message should name the channel id; got '{ex.Message}'.");
        }
    }
}
