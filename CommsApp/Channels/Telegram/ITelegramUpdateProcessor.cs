using Telegram.Bot;
using Telegram.Bot.Types;

namespace Comms.App.Channels.Telegram
{
    // The single decode -> verify -> complete -> answer path shared by every Telegram inbound
    // transport (long-poll and webhook). Both transports MUST route through this one place so
    // correlation/verify lives in exactly one spot (ADR-0002). The transport is responsible only
    // for delivering an Update and the client that should answer the callback query.
    public interface ITelegramUpdateProcessor
    {
        Task ProcessUpdateAsync(Update update, ITelegramBotClient client, CancellationToken ct);
    }
}
