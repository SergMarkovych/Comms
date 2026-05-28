using System.Text;
using Comms;
using Comms.Abstractions;
using Comms.Configuration;
using Microsoft.Extensions.Options;

namespace Comms.Tests;

public class CorrelationTokenServiceTests
{
    private static ICorrelationTokenService CreateService(string signingKey)
    {
        var options = Options.Create(new CommsOptions
        {
            DefaultChannel = "telegram",
            SigningKey = signingKey,
        });

        return new CorrelationTokenService(options);
    }

    [Fact]
    public void TryVerify_OfMintedToken_ReturnsTrue_AndSameRequestId()
    {
        var service = CreateService("super-secret-signing-key");
        var requestId = Guid.NewGuid();

        var token = service.Mint(requestId);
        var verified = service.TryVerify(token, out var roundTripped);

        Assert.True(verified);
        Assert.Equal(requestId, roundTripped);
    }

    [Fact]
    public void TryVerify_TamperedToken_ReturnsFalse_AndDefaultRequestId()
    {
        var service = CreateService("super-secret-signing-key");
        var requestId = Guid.NewGuid();
        var token = service.Mint(requestId);

        var flippedChar = token[0] == 'A' ? 'B' : 'A';
        var tampered = flippedChar + token[1..];

        var verified = service.TryVerify(tampered, out var roundTripped);

        Assert.False(verified);
        Assert.Equal(Guid.Empty, roundTripped);
    }

    [Fact]
    public void TryVerify_TruncatedToken_ReturnsFalse_AndDefaultRequestId()
    {
        var service = CreateService("super-secret-signing-key");
        var token = service.Mint(Guid.NewGuid());

        var truncated = token[..(token.Length / 2)];

        var verified = service.TryVerify(truncated, out var roundTripped);

        Assert.False(verified);
        Assert.Equal(Guid.Empty, roundTripped);
    }

    [Fact]
    public void TryVerify_TokenMintedWithDifferentKey_ReturnsFalse_AndDefaultRequestId()
    {
        var minter = CreateService("key-used-to-mint");
        var verifier = CreateService("a-completely-different-key");
        var requestId = Guid.NewGuid();

        var token = minter.Mint(requestId);
        var verified = verifier.TryVerify(token, out var roundTripped);

        Assert.False(verified);
        Assert.Equal(Guid.Empty, roundTripped);
    }

    [Fact]
    public void CallbackData_WithActionPrefix_IsAtMost64Bytes()
    {
        var service = CreateService("super-secret-signing-key");

        var token = service.Mint(Guid.NewGuid());
        var callbackData = "a:" + token;

        var byteCount = Encoding.UTF8.GetByteCount(callbackData);

        Assert.True(byteCount <= 64, $"callback_data was {byteCount} bytes; limit is 64.");
    }
}
