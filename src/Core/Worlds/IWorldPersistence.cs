using Magic.Utils;

namespace Magic.Worlds;

/// <summary>
/// Turns the world into bytes and puts it back from them. A gem provides it, and the world calls it
/// (<see cref="World.Save"/>, <see cref="World.RestoreAsync"/>).
/// </summary>
public interface IWorldPersistence
{
    /// <summary>
    /// Returns <paramref name="world"/> as bytes: its loaded domains, and how it differs from their files. Game thread.
    /// </summary>
    Result<byte[]> Save(World world);

    /// <summary>
    /// Puts <paramref name="world"/> back as <paramref name="bytes"/> hold it, in place of everything in it.
    /// </summary>
    /// <remarks>
    /// It returns why not when the bytes are not a save that it reads. Then the world stays as it was.
    /// </remarks>
    Task<Result> RestoreAsync(World world, byte[] bytes, IProgress<LoadProgress>? progress, CancellationToken cancel);
}
