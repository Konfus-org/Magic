using Magic.Utils;

namespace Magic.Worlds;

/// <summary>
/// The world as the last run saved it, which the next run of the same project starts from. It outlasts the runs.
/// </summary>
internal sealed class SavedWorld
{
    /// <summary>
    /// The save, which can still be in work, or null with none. The run that starts from it sets null.
    /// </summary>
    public Task<Result<byte[]>>? Bytes { get; set; }
}
