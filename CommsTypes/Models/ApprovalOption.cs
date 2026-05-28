namespace Comms.Models
{
    public sealed record ApprovalOption(string Id, string Label);

    public static class YesNo
    {
        public static ApprovalOption Confirm { get; } = new("confirm", "Confirm");

        public static ApprovalOption Deny { get; } = new("deny", "Deny");

        public static IReadOnlyList<ApprovalOption> Choices { get; } = [Confirm, Deny];
    }
}
