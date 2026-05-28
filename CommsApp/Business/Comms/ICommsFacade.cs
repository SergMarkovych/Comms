using Comms.Dto;
using Comms.Messages;
using Comms.Models;

namespace Comms.App.Business.Comms
{
    public interface ICommsFacade
    {
        Task<Result> Notify(NotifyMessage message);

        Task<Result<CreatedRequestDto>> CreateRequest(ApprovalRequest request);

        // A success envelope with a null Value means "still pending after the wait" (long-poll 204);
        // a non-null Value carries the resolved Answer (200).
        Task<Result<Answer>> AwaitAnswer(Guid requestId, TimeSpan wait);

        Task<Result<RequestStatusDto>> GetStatus(Guid requestId);
    }
}
