using Magic.Projects;

namespace Magic.GemName;

/// <summary>
/// The gem's object, which its <see cref="Gem.Register"/> makes. Magic calls the hooks that it implements every frame.
/// </summary>
public sealed class EntryPoint(GemNameSettings settings) : IGem
{
    private readonly Heartbeat _heartbeat = new(settings);

    /// <summary>
    /// How often the gem logs that it runs. Game thread.
    /// </summary>
    public GemNameSettings Settings { get; } = settings;

    public void Update(in Frame frame) => _heartbeat.Beat(frame);
}
