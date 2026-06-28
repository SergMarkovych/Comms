using System.Security.Cryptography;
using System.Text;
using Comms.App.Channels.Telegram;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Comms.App.Controllers
{
    // Telegram pushes updates here when a channel runs in Webhook mode. Telegram cannot present an
    // app bearer token, so the secret token IS the authentication: [AllowAnonymous] keeps this
    // endpoint open even if [Authorize] is wired globally later, and the secret-token check below
    // is the gate. Both inbound transports share TelegramUpdateProcessor (ADR-0002).
    [ApiController]
    [AllowAnonymous]
    [Route("webhook/telegram")]
    public sealed class TelegramWebhookController(
        IServiceProvider services,
        ITelegramUpdateProcessor processor) : ControllerBase
    {
        private const string SecretTokenHeader = "X-Telegram-Bot-Api-Secret-Token";

        [HttpPost("{channelId}")]
        public async Task<IActionResult> Receive(string channelId, CancellationToken ct)
        {
            // Validate the secret token FIRST, before reading or deserializing the body. An unknown
            // channel, missing header, or mismatched token is rejected without processing.
            var options = services.GetKeyedService<TelegramChannelOptions>(channelId);
            if (options?.WebhookSecretToken == null)
            {
                return Unauthorized();
            }

            if (!Request.Headers.TryGetValue(SecretTokenHeader, out var presented)
                || !SecretMatches(options.WebhookSecretToken, presented.ToString()))
            {
                return Unauthorized();
            }

            // Telegram serializes Update with snake_case + custom enum/polymorphic converters, so use
            // the library's own JsonSerializerOptions instead of ASP.NET model binding.
            Update update;
            using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
            {
                var body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                update = System.Text.Json.JsonSerializer.Deserialize<Update>(body, JsonBotAPI.Options);
            }

            if (update == null)
            {
                return BadRequest();
            }

            var client = services.GetRequiredKeyedService<ITelegramBotClient>(channelId);
            await processor.ProcessUpdateAsync(update, client, options.ChatId, options.ChannelId, ct).ConfigureAwait(false);
            return Ok();
        }

        private static bool SecretMatches(string expected, string presented)
        {
            if (string.IsNullOrEmpty(presented))
            {
                return false;
            }

            var expectedBytes = Encoding.UTF8.GetBytes(expected);
            var presentedBytes = Encoding.UTF8.GetBytes(presented);
            return CryptographicOperations.FixedTimeEquals(expectedBytes, presentedBytes);
        }
    }
}
