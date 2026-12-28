using Magic.Utils;

namespace Magic.Media.Pipeline;

/// <summary>
/// A part that makes assets from other assets: what Core looks for in each part that a gem makes.
/// </summary>
/// <remarks>
/// Implement <see cref="IAssetGenerator{T, TMade}"/>, which is one.
/// </remarks>
public interface IAssetGenerator
{
    /// <summary>
    /// Makes it generate its assets, until the subscription is disposed.
    /// </summary>
    internal Subscription RegisterWith(Assets assets);
}

/// <summary>
/// Makes assets of its own from the assets of one type: from each one whose <c>.meta</c> has its tag, such as the
/// sections of a terrain model, or from each one of the type, such as the levels of detail of a model.
/// </summary>
/// <remarks>
/// A gem gives one as a part (<c>Provides</c> in its <c>Register</c>). Core gives it to <see cref="Assets"/> when the
/// part is made, and removes it when the run ends. A generated asset is named by its source, the generator's tag and a
/// name that the generator reads (<see cref="Assets.GetGenerated{T, TMade}(AssetHandle{T}, string, string)"/>), and
/// loads as any asset does. It has its source's tags, so a generator can make assets from another generator's assets.
/// <see cref="Assets"/> keeps it in <see cref="AssetCache"/> under its own id and a version made from its source's
/// version and <see cref="IAssetCacheFormat{T}.Version"/>, so a load reads it there and the generator runs only when
/// that is dirty.
/// </remarks>
public interface IAssetGenerator<T, TMade> : IAssetGenerator, IAssetCacheFormat<TMade>
    where T : IAsset<T>
    where TMade : IAsset<TMade>
{
    /// <summary>
    /// The tag in the <c>.meta</c> of the assets that it makes assets from, such as <c>"tags": ["terrain"]</c>.
    /// </summary>
    /// <remarks>
    /// It is empty when it makes one asset from each asset of the type. The one asset of a generator with no tag is
    /// named for its type (<see cref="Assets.GetGenerated{T, TMade}(AssetHandle{T})"/>). <see cref="Assets"/> has the
    /// generator make it as its source is imported, so that a bake caches it.
    /// </remarks>
    string Tag { get; }

    /// <summary>
    /// Makes the asset that <paramref name="name"/> names from <paramref name="source"/>, or tells why there is none.
    /// </summary>
    /// <remarks>
    /// It runs on a worker thread, for several assets at the same time.
    /// </remarks>
    /// <param name="source">The asset to make it from.</param>
    /// <param name="sourceName">
    /// What <paramref name="source"/> is called in a log line: its path, or the name of a generated asset.
    /// </param>
    /// <param name="name">Which of its assets to make.</param>
    Result<TMade> Generate(T source, string sourceName, string name);

    Subscription IAssetGenerator.RegisterWith(Assets assets) => assets.RegisterGenerator(this);
}
