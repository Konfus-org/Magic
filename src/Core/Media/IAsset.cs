using Magic.Media.Pipeline;

namespace Magic.Media;

/// <summary>
/// Marks a sealed class that implements this of itself as an asset type, which a <see cref="AssetHandle{T}"/> names and
/// <see cref="Assets"/> loads.
/// </summary>
/// <remarks>
/// An asset type holds what its users read, never how its file was read. The <see cref="IAssetImporter{T}"/> that a
/// gem or Core gives for the type and the extension of the file reads the file. Every caller that loads an asset gets
/// the same object.
/// <para>
/// <see cref="Assets.GetDependencies"/> tells each <see cref="AssetHandle{T}"/> that its import reads from JSON, and
/// each asset that its import finds by path. Only an asset that its import loads for it makes it again when it
/// changes. A type that a cache or a generator makes holds no handle.
/// </para>
/// </remarks>
public interface IAsset<TSelf>
    where TSelf : IAsset<TSelf>
{
    /// <summary>
    /// The record of the settings that a <c>.meta</c> sets, each with its default, such as <see cref="TextureImport"/>;
    /// null when the type takes none.
    /// </summary>
    /// <remarks>
    /// A <c>.meta</c> key that the record does not have is an error. Core reads the record and gives it to the type's
    /// <see cref="IAssetImporter{T}"/> (<see cref="AssetFile.Import{TImport}"/>), which makes the asset with it. The
    /// record is in the JSON context of its assembly.
    /// </remarks>
    static virtual Type? ImportSettings => null;
}
