using Comms.App.Abstractions;
using Comms.App.Constants;
using Comms.App.Data.Requests;
using Comms.App.Engine;
using Comms.Dto;
using Comms.Messages;
using Comms.Models;
using Comms.Types.Configurations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Comms.App.Business.Comms
{
    public class CommsFacade(
        IApprovalEngine engine,
        IChannelFactory channelFactory,
        IPendingRequestStore store,
        IOptions<CommsSettings> settings,
        ILogger<CommsFacade> logger) : ICommsFacade
    {
        private readonly string _defaultChannel = settings.Value.DefaultChannel;

        public async Task<Result> Notify(NotifyMessage message)
        {
            if (message == null || string.IsNullOrWhiteSpace(message.Text))
            {
                return Result.Fail("ERRCMS001", ErrorMessages.GenericError);
            }

            var channelId = ResolveChannelId(message.ChannelId);
            if (string.IsNullOrWhiteSpace(channelId))
            {
                return Result.Fail("ERRCMS002", ErrorMessages.GenericError);
            }

            var outbound = string.Equals(message.ChannelId, channelId, StringComparison.Ordinal)
                ? message
                : message with { ChannelId = channelId };

            var channel = channelFactory.Get(channelId);
            await channel.SendAsync(outbound, CancellationToken.None).ConfigureAwait(false);

            return Result.Ok();
        }

        public async Task<Result<CreatedRequestDto>> CreateRequest(ApprovalRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Question))
            {
                return Result<CreatedRequestDto>.Fail("ERRCMS003", ErrorMessages.GenericError);
            }

            var channelId = ResolveChannelId(request.ChannelId);
            if (string.IsNullOrWhiteSpace(channelId))
            {
                return Result<CreatedRequestDto>.Fail("ERRCMS004", ErrorMessages.GenericError);
            }

            var resolved = string.Equals(request.ChannelId, channelId, StringComparison.Ordinal)
                ? request
                : request with { ChannelId = channelId };

            // Persist + mint the token BEFORE sending so an inbound reply can never beat the durable row.
            var ticket = await engine.CreatePendingAsync(resolved, CancellationToken.None).ConfigureAwait(false);

            var channel = channelFactory.Get(channelId);
            await channel.AskAsync(resolved, ticket.Token, CancellationToken.None).ConfigureAwait(false);

            return Result<CreatedRequestDto>.Ok(new CreatedRequestDto { RequestId = ticket.RequestId });
        }

        public async Task<Result<Answer>> AwaitAnswer(Guid requestId, TimeSpan wait)
        {
            var answer = await engine.AwaitAnswerAsync(requestId, wait, CancellationToken.None).ConfigureAwait(false);

            // Null is a legitimate success outcome: still pending after the wait window (long-poll 204).
            return Result<Answer>.Ok(answer);
        }

        public async Task<Result<RequestStatusDto>> GetStatus(Guid requestId)
        {
            var row = await store.GetRowAsync(requestId, CancellationToken.None).ConfigureAwait(false);
            if (row == null)
            {
                logger.LogInformation("Status requested for unknown request {RequestId}", requestId);
                return Result<RequestStatusDto>.Fail("ERRCMS005", ErrorMessages.GenericError);
            }

            return Result<RequestStatusDto>.Ok(new RequestStatusDto
            {
                RequestId = row.RequestId,
                Status = row.Status.ToString(),
                Answer = PendingRequestMapper.ToAnswer(row),
            });
        }

        private string ResolveChannelId(string requested) =>
            string.IsNullOrWhiteSpace(requested) ? _defaultChannel : requested;
    }
}
