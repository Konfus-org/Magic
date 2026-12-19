using System.ComponentModel;
using Magic.Projects;

namespace Magic.Bridge;

/// <summary>
/// How often the gem logs that it runs.
/// </summary>
[Category("Bridge")]
public sealed class BridgeSettings : ISettings
{
    public string? StreamTarget { get; set; }
}
