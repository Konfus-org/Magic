using System.Collections.Concurrent;
using System.Collections.Immutable;
using Magic.Graphics.Shaders;
using Magic.Utils;

namespace Magic.Testing;

/// <summary>
/// A shader compiler that reflects each material shader as a struct with one field: a color named <c>Tint</c>, or as
/// the test says in <see cref="Fields"/>.
/// </summary>
/// <remarks>
/// The failures draw with a color too, so the struct has room for it. It compiles only the shaders of
/// <see cref="Compiles"/>.
/// </remarks>
public sealed class FakeShaderCompiler : IShaderCompiler
{
    /// <summary>
    /// The fields of the structs that are not a color, by the name of the struct.
    /// </summary>
    public Dictionary<string, ImmutableArray<ShaderField>> Fields { get; } = [];

    /// <summary>
    /// The names of the structs that the compiler cannot reflect, as when an edit broke their file.
    /// </summary>
    public HashSet<string> Broken { get; } = [];

    /// <summary>
    /// The constants that the structs declare, by the name of the struct and of the constant. The others declare none.
    /// </summary>
    public Dictionary<(string Struct, string Constant), long> Constants { get; } = [];

    /// <summary>
    /// The contract that a struct implements, or why the compiler cannot tell, by the name of the struct. The others
    /// implement none.
    /// </summary>
    public Dictionary<string, Result<string>> Contracts { get; } = [];

    /// <summary>
    /// What a compile of an entry gives, by the name of the entry. The others do not compile.
    /// </summary>
    /// <remarks>
    /// A task that has not ended is a compile that still runs.
    /// </remarks>
    public ConcurrentDictionary<string, Task<Result<CompiledShader>>> Compiles { get; } = [];

    /// <summary>
    /// The name of each entry that was to be compiled, in the order that the compiles started.
    /// </summary>
    public ConcurrentQueue<string> Started { get; } = [];

    public Task<Result<CompiledShader>> CompileAsync(ShaderEntry entry, CancellationToken cancel)
    {
        // Taken before the start is told, so that a test that saw the start can give the next compile.
        Task<Result<CompiledShader>> compile = Compiles.GetValueOrDefault(
            entry.Name,
            Task.FromResult<Result<CompiledShader>>(Result.Failure("The test compiles no such shader."))
        );
        Started.Enqueue(entry.Name);

        return compile;
    }

    public Task<Result<ImmutableArray<ShaderField>>> ReflectAsync(ShaderTypeArgument type, CancellationToken cancel) =>
        Task.FromResult<Result<ImmutableArray<ShaderField>>>(
            Broken.Contains(type.Type)
                ? Result.Failure("The file of the struct is broken.")
                : Result.Success(Fields.GetValueOrDefault(type.Type, [new ShaderField("Tint", 0, 16, "float4")]))
        );

    public Task<Result<long>> ReflectConstantAsync(ShaderTypeArgument type, string name, CancellationToken cancel) =>
        Task.FromResult<Result<long>>(
            Constants.TryGetValue((type.Type, name), out long value)
                ? Result.Success(value)
                : Result.Failure("The struct has no such constant.")
        );

    public Task<Result<bool>> ReflectConformsAsync(ShaderTypeArgument type, string contract, CancellationToken cancel)
    {
        if (!Contracts.TryGetValue(type.Type, out Result<string> implemented))
            return Task.FromResult(Result.Success(false));

        return Task.FromResult(
            implemented.Ok ? Result.Success(implemented.Value == contract) : Result.Failure(implemented.Error)
        );
    }
}
