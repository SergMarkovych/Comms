using System.Security.Cryptography;
using System.Text;
using Comms.App.Abstractions;
using Comms.Types.Configurations;
using Microsoft.Extensions.Options;

namespace Comms.App.Services
{
    public sealed class CorrelationTokenService : ICorrelationTokenService
    {
        // Telegram callback_data is "<action>:<token>" and must be <= 64 bytes. With a
        // 1-char action ("a"/"r") and the ":" separator, the token has a 62-byte budget.
        // requestId (16) + signature (16) = 32 raw bytes -> 43 base64url chars, so the
        // full callback_data is 45 bytes, comfortably inside the 64-byte limit.
        private const int RequestIdLength = 16;
        private const int SignatureLength = 16;
        private const int PayloadLength = RequestIdLength + SignatureLength;

        private readonly byte[] _signingKey;

        public CorrelationTokenService(IOptions<CommsSettings> options)
        {
            ArgumentNullException.ThrowIfNull(options);

            var key = options.Value.SigningKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException(
                    "Comms.SigningKey must be configured before minting correlation tokens.",
                    nameof(options));
            }

            _signingKey = Encoding.UTF8.GetBytes(key);
        }

        public string Mint(Guid requestId)
        {
            Span<byte> payload = stackalloc byte[PayloadLength];

            var idBytes = payload[..RequestIdLength];
            requestId.TryWriteBytes(idBytes);

            var signature = ComputeSignature(idBytes);
            signature.AsSpan(0, SignatureLength).CopyTo(payload[RequestIdLength..]);

            return Base64UrlEncode(payload);
        }

        public bool TryVerify(string token, out Guid requestId)
        {
            requestId = default;

            if (string.IsNullOrEmpty(token))
            {
                return false;
            }

            if (!TryBase64UrlDecode(token, out var payload) || payload.Length != PayloadLength)
            {
                return false;
            }

            var idBytes = payload.AsSpan(0, RequestIdLength);
            var providedSignature = payload.AsSpan(RequestIdLength, SignatureLength);

            var expectedSignature = ComputeSignature(idBytes);
            if (!CryptographicOperations.FixedTimeEquals(
                    providedSignature, expectedSignature.AsSpan(0, SignatureLength)))
            {
                return false;
            }

            requestId = new Guid(idBytes);
            return true;
        }

        private byte[] ComputeSignature(ReadOnlySpan<byte> idBytes) =>
            HMACSHA256.HashData(_signingKey, idBytes);

        private static string Base64UrlEncode(ReadOnlySpan<byte> bytes)
        {
            var base64 = Convert.ToBase64String(bytes);
            return base64.TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static bool TryBase64UrlDecode(string value, out byte[] bytes)
        {
            bytes = [];

            var builder = new StringBuilder(value.Length + 3);
            builder.Append(value.Replace('-', '+').Replace('_', '/'));
            switch (builder.Length % 4)
            {
                case 2:
                    builder.Append("==");
                    break;
                case 3:
                    builder.Append('=');
                    break;
                case 1:
                    return false;
            }

            try
            {
                bytes = Convert.FromBase64String(builder.ToString());
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }
    }
}
