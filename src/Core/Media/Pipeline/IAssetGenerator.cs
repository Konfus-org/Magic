using Magic.Files;
using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// Makes assets of its own from each asset of one type whose <c>.meta</c> has its tag, such as the sections of a
/// terrain model.
/// </summary>
/// <remarks>
/// A gem registers one with <see cref="Assets"/> for as long as it runs. A generated asset is named by its source, the
/// generator's tag and a name that the generator reads (<see cref="Assets.GetGenerated{T, TMade}"/>), and loads as
/// any asset does. It has its source's tags, so a generator can make assets from another generator's assets.
/// <see cref="Assets"/> keeps it in <see cref="BuildCache"/> under its own id and a version made from its source's
/// version and <see cref="ICache{T}.Version"/>, so a load reads it there and the generator runs only when that is
/// dirty.
/// </remarks>
public interface IAssetGenerator<T, TMade> : ICache<TMade>
    where T : IAsset<T>
    where TMade : IAsset<TMade>
{
    /// <summary>
    /// The tag in the <c>.meta</c> of the assets that it makes assets from, such as <c>"tags": ["terrain"]</c>.
    /// </summary>
    string Tag { get; }

    /// <summary>
    /// Makes the asset that <paramref name="name"/> names from <paramref name="source"/>, or tells why there is none.
    /// </summary>
    /// <remarks>
    /// It runs on a worker thread, for several assets at the same time.
    /// </remarks>
    Result<TMade> Generate(T source, string name);
}
