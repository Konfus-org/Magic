using Magic.Debugging;
using Magic.Projects;

namespace Magic.FrameStreaming;

/// <summary>
/// Logs that the gem runs, one time every <see cref="FrameStreamingSettings.HeartbeatFrames"/> frames.
/// </summary>
internal sealed class Heartbeat(FrameStreamingSettings settings)
{
    public void Beat(in Frame frame)
    {
        if (settings.HeartbeatFrames > 0 && frame.Index % settings.HeartbeatFrames == 0)
            Log.Info($"FrameStreaming is running, at frame {frame.Index}.");
    }
}
