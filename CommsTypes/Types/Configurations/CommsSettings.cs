using System.ComponentModel.DataAnnotations;

namespace Comms.Types.Configurations
{
    public sealed class CommsSettings
    {
        public const string SectionName = "Comms";

        [Required(AllowEmptyStrings = false)]
        public string DefaultChannel { get; set; } = string.Empty;

        [Required(AllowEmptyStrings = false)]
        public string SigningKey { get; set; } = string.Empty;

        public InboundOwner InboundOwner { get; set; } = InboundOwner.InProcess;

        public StoreKind Store { get; set; } = StoreKind.Sqlite;

        public Dictionary<string, ChannelSettings> Channels { get; set; } = [];

        public RequestOptions Requests { get; set; } = new();

        public SentOptions Sent { get; set; } = new();
    }
}
