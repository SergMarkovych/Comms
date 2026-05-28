using System.ComponentModel.DataAnnotations;

namespace Comms.Configuration;

public sealed class ChannelSettings
{
    [Required]
    public string Mode { get; set; } = string.Empty;

    public Dictionary<string, string> Settings { get; set; } = [];
}
