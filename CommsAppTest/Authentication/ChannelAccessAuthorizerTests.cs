using Comms.App.Services;
using Comms.Tests.TestSupport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Authentication
{
    // AB#718: the pure channel-access decision over the principal's channel claim. Admin ("*") reaches
    // everything incl. the all-channels (null) operation; a per-channel key reaches only its own channel
    // and never the all-channels operation; an absent/empty claim is denied outright.
    [TestClass]
    public class ChannelAccessAuthorizerTests
    {
        private readonly ChannelAccessAuthorizer _authorizer = new();

        [TestMethod]
        public void Admin_AllowsNamedChannel()
        {
            Assert.IsTrue(_authorizer.IsAuthorized(TestPrincipals.Admin(), "cha"),
                "Admin must reach any named channel.");
        }

        [TestMethod]
        public void Admin_AllowsAllChannels_NullTarget()
        {
            Assert.IsTrue(_authorizer.IsAuthorized(TestPrincipals.Admin(), targetChannel: null),
                "Admin must reach the all-channels (null) operation.");
        }

        [TestMethod]
        public void ChannelKey_AllowsOwnChannel()
        {
            Assert.IsTrue(_authorizer.IsAuthorized(TestPrincipals.ForChannel("cha"), "cha"),
                "A per-channel key must reach its own channel.");
        }

        [TestMethod]
        public void ChannelKey_DeniesOtherChannel()
        {
            Assert.IsFalse(_authorizer.IsAuthorized(TestPrincipals.ForChannel("cha"), "chb"),
                "A per-channel key must NOT reach another channel.");
        }

        [TestMethod]
        public void ChannelKey_DeniesAllChannels_NullTarget()
        {
            Assert.IsFalse(_authorizer.IsAuthorized(TestPrincipals.ForChannel("cha"), targetChannel: null),
                "A per-channel key must NOT reach the all-channels (null) operation — that is admin-only.");
        }

        [TestMethod]
        public void NoClaim_Denied()
        {
            Assert.IsFalse(_authorizer.IsAuthorized(TestPrincipals.None(), "cha"),
                "An identity with no channel claim must be denied.");
        }

        [TestMethod]
        public void NullUser_Denied()
        {
            Assert.IsFalse(_authorizer.IsAuthorized(user: null, "cha"),
                "A null principal must be denied (defensive).");
        }

        // Bearer/Entra regression guard: an AUTHENTICATED principal with NO channel claim must reach
        // every channel (incl. the all-channels null target). Per-channel scoping is ApiKey-only; under
        // Mode=Entra/Both a JWT caller carries no channel claim and previously had full control-plane
        // access, so the authorizer must not 403 it.
        [TestMethod]
        public void AuthenticatedNoChannelClaim_AllowsNamedChannel()
        {
            Assert.IsTrue(_authorizer.IsAuthorized(TestPrincipals.AuthenticatedNoChannel(), "cha"),
                "An authenticated Bearer/Entra caller (no channel claim) must reach any named channel.");
        }

        [TestMethod]
        public void AuthenticatedNoChannelClaim_AllowsAllChannels_NullTarget()
        {
            Assert.IsTrue(_authorizer.IsAuthorized(TestPrincipals.AuthenticatedNoChannel(), targetChannel: null),
                "An authenticated Bearer/Entra caller must reach the all-channels (null) operation too.");
        }
    }
}
