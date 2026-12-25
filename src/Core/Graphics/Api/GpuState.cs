namespace Magic.Graphics.Api;

/// <summary>
/// The state of something that is made for the GPU in the background, such as a shader or an asset.
/// </summary>
public enum GpuState : byte
{
    /// <summary>
    /// It is made for the first time, so there is nothing to use yet.
    /// </summary>
    Loading,

    /// <summary>
    /// It is made from its source as the source is now.
    /// </summary>
    Ready,

    /// <summary>
    /// It was not made, so there is nothing to use.
    /// </summary>
    Failed,

    /// <summary>
    /// Its source changed, so it is made again.
    /// </summary>
    /// <remarks>
    /// What was made before stays in use until the new one is made, and also if the new one fails.
    /// </remarks>
    Reloading,
}

public static class GpuStateExtensions
{
    extension(GpuState state)
    {
        /// <summary>
        /// Whether there is something to use: it is ready, or what was made before stays in use while it is made
        /// again.
        /// </summary>
        public bool IsUsable => state is GpuState.Ready or GpuState.Reloading;
    }
}
