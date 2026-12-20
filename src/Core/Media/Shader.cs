namespace Magic.Media;

/// <summary>
/// The source text of a Slang module, which a renderer compiles for its GPU.
/// </summary>
/// <remarks>
/// A module is named by its asset directory's root and its path, as <c>import DeferredRendering.Prepass;</c> or
/// <c>import Magic.Core.Heap;</c> (<see cref="FindModule"/>). An asset names a shader that implements a contract of the
/// shader library (<c>docs/SHADERS.md</c>), such as a material. The other shaders are the passes of a renderer and the
/// modules that they share.
/// </remarks>
[AssetFormat(AssetFileFormat.Text)]
public sealed class Shader : IAsset<Shader>
{
    // The folder of the shaders in an asset directory that holds more types, such as Magic's built-in one.
    private const string ShadersFolder = "Shaders";

    private const string Extension = ".slang";

    public required string Text { get; init; }

    /// <summary>
    /// The asset path of <paramref name="module"/>, a module name with <c>/</c> or <c>.</c> between its parts, its
    /// asset directory's root first.
    /// </summary>
    /// <remarks>
    /// <c>R/X/Y</c> is the shader at <c>R/Shaders/X/Y.slang</c> when that asset exists, else at <c>R/X/Y.slang</c>.
    /// Thus a gem's shaders sit directly in its <c>Resources/</c>, and Magic's and a project's in their
    /// <c>Shaders/</c> folder. When neither exists, it is the second, so that a message names it.
    /// </remarks>
    public static string FindModule(Assets assets, string module)
    {
        string name = module.Replace('.', '/');
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0)
        {
            string inShaders = $"{name[..slash]}/{ShadersFolder}/{name[(slash + 1)..]}{Extension}";
            if (assets.Find<Shader>(inShaders) != AssetHandle<Shader>.None)
                return inShaders;
        }

        return name + Extension;
    }

    /// <summary>
    /// The module name of the shader at asset path <paramref name="path"/>: the path without <c>.slang</c> and without
    /// a <c>Shaders/</c> folder after the root, as <c>Magic/Core/Heap</c> for <c>Magic/Shaders/Core/Heap.slang</c>.
    /// </summary>
    /// <remarks>
    /// It is the name that <see cref="FindModule"/> takes back to <paramref name="path"/>.
    /// </remarks>
    public static string GetModuleName(string path)
    {
        string name = path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? path[..^Extension.Length] : path;
        int slash = name.IndexOf('/', StringComparison.Ordinal);
        string inShaders = $"/{ShadersFolder}/";

        return slash > 0 && name.AsSpan(slash).StartsWith(inShaders, StringComparison.Ordinal)
            ? name[..slash] + name[(slash + inShaders.Length - 1)..]
            : name;
    }
}
