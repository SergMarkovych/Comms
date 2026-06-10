using System.Collections.Concurrent;
using Telegram.Bot;
using Telegram.Bot.Args;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests.Abstractions;
using Telegram.Bot.Types;

namespace Comms.Tests.Channels.Telegram
{
    // Telegram.Bot's SendMessage / AnswerCallbackQuery are extension methods that delegate to the
    // single interface method SendRequest<TResponse>(IRequest<TResponse>, ct). Faking that one
    // method lets tests capture the request objects without touching the real Telegram API.
    public sealed class FakeTelegramBotClient : ITelegramBotClient
    {
        // The MessageThreadId handed back for every CreateForumTopic so tests can assert the service
        // surfaces the bot client's id rather than a fabricated one.
        public const int CreatedThreadId = 4242;

        public ConcurrentQueue<IRequest> Requests { get; } = new();

        public Task<TResponse> SendRequest<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Requests.Enqueue(request);

            // SendMessage returns Message; CreateForumTopic returns ForumTopic; AnswerCallbackQuery and
            // CloseForumTopic return bool. Hand back a shaped value of the requested type so the awaiting
            // extension method completes.
            object result = typeof(TResponse) == typeof(Message)
                ? new Message()
                : typeof(TResponse) == typeof(ForumTopic)
                    ? new ForumTopic { MessageThreadId = CreatedThreadId }
                    : typeof(TResponse) == typeof(bool)
                        ? true
                        : default(TResponse);

            return Task.FromResult((TResponse)result);
        }

        public bool LocalBotServer => false;

        public long BotId => 1;

        public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(1);

        public IExceptionParser ExceptionsParser { get; set; }

        public event AsyncEventHandler<ApiRequestEventArgs> OnMakingApiRequest { add { } remove { } }

        public event AsyncEventHandler<ApiResponseEventArgs> OnApiResponseReceived { add { } remove { } }

        public Task<bool> TestApi(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task DownloadFile(string filePath, Stream destination, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DownloadFile(TGFile file, Stream destination, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
