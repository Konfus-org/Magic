using System.Collections.Immutable;
using Magic.Media;

namespace Magic.Graphics.Shaders;

/// <summary>
/// One entry point to compile: a function of a <see cref="Shader"/> module, its stage and its type arguments.
/// </summary>
/// <remarks>
/// The type arguments are in the order of the generic parameters. Equal entries compile to the same code, so the
/// compiled shader is cached by entry.
/// </remarks>
public readonly record struct ShaderEntry
{
    public ShaderEntry() { }

    public required AssetHandle<Shader> Module { get; init; }

    public required string Name { get; init; }

    public required ShaderStage Stage { get; init; }

    public ImmutableArray<ShaderTypeArgument> TypeArguments { get; init; } = [];

    /// <summary>
    /// The entry <paramref name="name"/> of <paramref name="module"/>, a module name as
    /// <see cref="ShaderModuleNames.GetModulePath"/> takes it, such as <c>Magic/Core/Output</c> or
    /// <c>DeferredRendering/Prepass</c>.
    /// </summary>
    public static ShaderEntry Create(
        Assets assets,
        string module,
        string name,
        ShaderStage stage = ShaderStage.Compute
    ) =>
        new()
        {
            Module = assets.Find<Shader>(ShaderModuleNames.GetModulePath(assets, module)),
            Name = name,
            Stage = stage,
        };

    /// <summary>
    /// The same entry of the same module in the same stage, with the same type arguments in the same order.
    /// </summary>
    public bool Equals(ShaderEntry other) =>
        Module == other.Module
        && Name == other.Name
        && Stage == other.Stage
        && TypeArguments.AsSpan().SequenceEqual(other.TypeArguments.AsSpan());

    public override int GetHashCode() => HashCode.Combine(Module, Name, Stage);
}
