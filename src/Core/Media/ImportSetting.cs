namespace Magic.Media;

/// <summary>
/// An import setting of an asset type (<see cref="IAsset{TSelf}.ImportSettings"/>): a property that a <c>.meta</c>
/// sets under its camelCase name, such as a texture's <c>"wrap"</c>.
/// </summary>
/// <param name="Property">The name in C# of the property.</param>
/// <param name="Default">
/// Its value when the <c>.meta</c> does not set it, of the property's type: the same as its initializer.
/// </param>
public readonly record struct ImportSetting(string Property, object? Default);
