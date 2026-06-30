using System.Collections.Generic;
using Comms.App.DependencyInjection;
using Comms.Types.Configurations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Authentication
{
    // AB#718 fail-loud config (house rule: safety-critical config must crash startup, not resolve to an
    // ambiguous identity). A per-channel ApiKey equal to the admin key would silently escalate that
    // channel to all-channels access; two channels sharing a key make the authenticated identity
    // nondeterministic. Both must throw where the channel keys are assembled.
    [TestClass]
    public class ChannelKeyCollisionTests
    {
        private const string AdminKey = "admin-key";

        [TestMethod]
        public void ChannelKeyEqualsAdminKey_Throws()
        {
            var channels = new Dictionary<string, ChannelSettings>
            {
                ["cha"] = Channel(AdminKey),
            };

            var ex = Assert.ThrowsExactly<System.InvalidOperationException>(
                () => ServicesExtensions.BuildChannelKeys(channels, AdminKey));

            StringAssert.Contains(ex.Message, "cha",
                $"The failure must name the offending channel; got '{ex.Message}'.");
            StringAssert.Contains(ex.Message, "admin",
                $"The failure must explain the admin-key collision; got '{ex.Message}'.");
        }

        [TestMethod]
        public void TwoChannelsShareAKey_Throws()
        {
            var channels = new Dictionary<string, ChannelSettings>
            {
                ["cha"] = Channel("shared-key"),
                ["chb"] = Channel("shared-key"),
            };

            var ex = Assert.ThrowsExactly<System.InvalidOperationException>(
                () => ServicesExtensions.BuildChannelKeys(channels, AdminKey));

            StringAssert.Contains(ex.Message, "cha",
                $"The failure must name the first owner; got '{ex.Message}'.");
            StringAssert.Contains(ex.Message, "chb",
                $"The failure must name the colliding channel; got '{ex.Message}'.");
        }

        [TestMethod]
        public void DistinctKeys_Build_NoThrow()
        {
            var channels = new Dictionary<string, ChannelSettings>
            {
                ["cha"] = Channel("key-a"),
                ["chb"] = Channel("key-b"),
                ["chc"] = new(), // no ApiKey => skipped, not an error
            };

            var result = ServicesExtensions.BuildChannelKeys(channels, AdminKey);

            Assert.AreEqual(2, result.Count, "Only channels with a non-blank ApiKey are mapped.");
            Assert.AreEqual("key-a", result["cha"], "Channel A's key must map to channel A.");
            Assert.AreEqual("key-b", result["chb"], "Channel B's key must map to channel B.");
        }

        [TestMethod]
        public void BlankChannelKey_Skipped_NotMappedNotThrow()
        {
            var channels = new Dictionary<string, ChannelSettings>
            {
                ["cha"] = Channel("   "),
            };

            var result = ServicesExtensions.BuildChannelKeys(channels, AdminKey);

            Assert.AreEqual(0, result.Count, "A blank/whitespace ApiKey must never authorize a channel.");
        }

        private static ChannelSettings Channel(string apiKey) =>
            new() { Mode = "Webhook", Settings = new Dictionary<string, string> { ["ApiKey"] = apiKey } };
    }
}
