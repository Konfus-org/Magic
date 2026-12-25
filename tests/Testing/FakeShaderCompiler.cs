using System.Collections.Immutable;
using Magic.Graphics.Shaders;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// A shader compiler that reflects each material shader as a struct with one field: a colour named <c>Tint</c>.
/// </summary>
/// <remarks>
/// The failures draw with a colour too, so the struct has room for it. It compiles no shader.
/// </remarks>
public sealed class FakeShaderCompiler : IShaderCompiler
{
    public Task<Result<CompiledShader>> CompileAsync(ShaderEntry entry, CancellationToken cancel) =>
        Task.FromResult<Result<CompiledShader>>(Result.Failure("The test compiles no shader."));

    public Task<Result<ImmutableArray<ShaderField>>> ReflectAsync(ShaderTypeArgument type, CancellationToken cancel) =>
        Task.FromResult(Result.Success<ImmutableArray<ShaderField>>([new ShaderField("Tint", 0, 16, "float4")]));

    public Task<Result<long>> ReflectConstantAsync(ShaderTypeArgument type, string name, CancellationToken cancel) =>
        Task.FromResult<Result<long>>(Result.Failure("The struct has no such constant."));

    public Task<Result<bool>> ReflectConformsAsync(
        ShaderTypeArgument type,
        string contract,
        CancellationToken cancel
    ) => Task.FromResult(Result.Success(false));
}
