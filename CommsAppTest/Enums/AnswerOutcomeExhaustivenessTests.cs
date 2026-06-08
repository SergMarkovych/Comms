using Comms.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Comms.Tests.Enums
{
    [TestClass]
    public sealed class AnswerOutcomeExhaustivenessTests
    {
        [TestMethod]
        public void AnswerOutcome_members_match_audited_set()
        {
            EnumExhaustivenessGuard.VerifyAudited<AnswerOutcome>(
                auditedMembers: new[] { "Answered", "TimedOut" },
                consumers: new ConsumerAudit[]
                {
                    new("CommsApp/Data/Requests/PendingRequestMapper.cs (== TimedOut ternary, both directions)", "explicit TimedOut, else Answered"),
                    new("CommsApp/Data/Requests/SqlitePendingRequestStore.cs (== TimedOut ternary)", "explicit TimedOut, else Answered"),
                    new("CommsTypes/Models/Answer.cs (IsConfirmed: == Answered)", "explicit Answered"),
                });
        }
    }
}
