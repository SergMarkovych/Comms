using System.Text;
using Comms.App.Abstractions;
using Comms.App.Services;
using Comms.Types.Configurations;
using Microsoft.Extensions.Options;

namespace Comms.Tests.Comms
{
    [TestClass]
    public class CorrelationTokenServiceTests
    {
        private static ICorrelationTokenService CreateService(string signingKey)
        {
            var options = Options.Create(new CommsSettings
            {
                DefaultChannel = "telegram",
                SigningKey = signingKey,
            });

            return new CorrelationTokenService(options);
        }

        [TestMethod]
        public void TryVerify_OfMintedToken_ReturnsTrue_AndSameRequestId()
        {
            var service = CreateService("super-secret-signing-key");
            var requestId = Guid.NewGuid();

            var token = service.Mint(requestId);
            var verified = service.TryVerify(token, out var roundTripped);

            Assert.IsTrue(verified, "A freshly minted token should verify.");
            Assert.AreEqual(requestId, roundTripped,
                $"Round-tripped requestId {roundTripped} should match minted {requestId}.");
        }

        [TestMethod]
        public void TryVerify_TamperedToken_ReturnsFalse_AndDefaultRequestId()
        {
            var service = CreateService("super-secret-signing-key");
            var requestId = Guid.NewGuid();
            var token = service.Mint(requestId);

            var flippedChar = token[0] == 'A' ? 'B' : 'A';
            var tampered = flippedChar + token[1..];

            var verified = service.TryVerify(tampered, out var roundTripped);

            Assert.IsFalse(verified, "A tampered token must not verify.");
            Assert.AreEqual(Guid.Empty, roundTripped,
                $"Tampered token should yield empty requestId; got {roundTripped}.");
        }

        [TestMethod]
        public void TryVerify_TruncatedToken_ReturnsFalse_AndDefaultRequestId()
        {
            var service = CreateService("super-secret-signing-key");
            var token = service.Mint(Guid.NewGuid());

            var truncated = token[..(token.Length / 2)];

            var verified = service.TryVerify(truncated, out var roundTripped);

            Assert.IsFalse(verified, "A truncated token must not verify.");
            Assert.AreEqual(Guid.Empty, roundTripped,
                $"Truncated token should yield empty requestId; got {roundTripped}.");
        }

        [TestMethod]
        public void TryVerify_TokenMintedWithDifferentKey_ReturnsFalse_AndDefaultRequestId()
        {
            var minter = CreateService("key-used-to-mint");
            var verifier = CreateService("a-completely-different-key");
            var requestId = Guid.NewGuid();

            var token = minter.Mint(requestId);
            var verified = verifier.TryVerify(token, out var roundTripped);

            Assert.IsFalse(verified, "A token verified with a different key must not verify.");
            Assert.AreEqual(Guid.Empty, roundTripped,
                $"Wrong-key verification should yield empty requestId; got {roundTripped}.");
        }

        [TestMethod]
        public void CallbackData_WithActionPrefix_IsAtMost64Bytes()
        {
            var service = CreateService("super-secret-signing-key");

            var token = service.Mint(Guid.NewGuid());
            var callbackData = "a:" + token;

            var byteCount = Encoding.UTF8.GetByteCount(callbackData);

            Assert.IsTrue(byteCount <= 64, $"callback_data was {byteCount} bytes; limit is 64.");
        }
    }
}
