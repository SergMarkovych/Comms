using Telegram.Bot;
using Telegram.Bot.Types;

namespace Comms.App.Channels.Telegram
{
    // The single decode -> verify -> complete -> answer path shared by every Telegram inbound
    // transport (long-poll and webhook). Both transports MUST route through this one place so
    // correlation/verify lives in exactly one spot (ADR-0002). The transport is responsible only
    // for delivering an Update, the client that should answer the callback query, and the channel's
    // configured owner chat id — the ChatId-only authz gate for inbound messages (ADR-0007).
    public interface ITelegramUpdateProcessor
    {
        Task ProcessUpdateAsync(Update update, ITelegramBotClient client, string ownerChatId, string channelId, CancellationToken ct);
    }
}
