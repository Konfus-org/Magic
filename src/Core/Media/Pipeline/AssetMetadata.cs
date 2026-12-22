using System.Collections.Immutable;

namespace Magic.Media.Pipeline;

/// <summary>
/// The values of an asset type's <see cref="IAsset{TSelf}.ImportSettings"/> for one file: as its <c>.meta</c> sets
/// them, else their defaults.
/// </summary>
/// <remarks>
/// An <see cref="IAssetImporter{T}"/> reads its import settings from it:
/// <c>file.Metadata.Get&lt;TextureWrap&gt;(nameof(Texture.Wrap))</c>.
/// </remarks>
public sealed class AssetMetadata
{
    private readonly ImmutableDictionary<string, object?> _values;

    internal AssetMetadata(ImmutableDictionary<string, object?> values) => _values = values;

    /// <summary>
    /// The value of the import setting <paramref name="property"/>, by its name in C#.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// If <paramref name="property"/> is no import setting of the type, or its value is not a
    /// <typeparamref name="TValue"/>.
    /// </exception>
    public TValue Get<TValue>(string property)
    {
        if (!_values.TryGetValue(property, out object? value))
            throw new ArgumentException($"{property} is no import setting.", nameof(property));

        return value is TValue typed
            ? typed
            : throw new ArgumentException(
                $"{property} is a {value?.GetType().Name ?? "null"}, not a {typeof(TValue).Name}.",
                nameof(property)
            );
    }
}
