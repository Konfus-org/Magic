using System.Collections.Immutable;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.SlangShaderCompiler.Tests;

/// <summary>
/// What the compiler does before it asks Slang: it finds the modules of a shader, and reads the shader from the cache.
/// </summary>
public sealed class ShaderCompilerTests
{
    private const string Name = "Paint.slang";

    [Fact]
    public void AShaderThatIsNotAnAssetFails()
    {
        using TestRun run = new(Registration.Register);

        Result<CompiledShader> compiled = Compile(run, CreateEntry(module: 9));

        Assert.Equal("the shader 9 is not an asset.", compiled.Error);
    }

    [Fact]
    public void ATypeArgumentThatIsNotAnAssetFails()
    {
        using TestRun run = new(Registration.Register);
        run.WriteAsset<Shader>(Name, 1, string.Empty);
        ShaderEntry entry = CreateEntry(module: 1) with { TypeArguments = [new(new AssetHandle<Shader>(9), "Sand")] };

        Result<CompiledShader> compiled = Compile(run, entry);

        Assert.Equal("the shader 9 is not an asset.", compiled.Error);
    }

    [Fact]
    public void AShaderWithAMissingImportFails()
    {
        using TestRun run = new(Registration.Register);
        run.WriteAsset<Shader>(Name, 1, "import Tests.Light;");

        Result<CompiledShader> compiled = Compile(run, CreateEntry(module: 1));

        Assert.Equal("Tests/Paint.slang imports Tests/Light.slang: there is no Tests/Light.slang.", compiled.Error);
    }

    [Fact]
    public void AShaderInTheCacheIsNotCompiled()
    {
        // The text is no Slang, so a compile of it fails.
        const string Text = "not a shader";
        const string Path = "Tests/Paint.slang";
        using TestRun run = new(Registration.Register);
        run.WriteAsset<Shader>(Name, 1, Text);
        run.Get<SlangShaderCompilerSettings>().ShaderOptimization = ShaderOptimization.None;
        ShaderEntry entry = CreateEntry(module: 1);
        ulong key = ShaderCache.GetKey(Path, entry, [], ShaderOptimization.None);
        ulong version = ShaderCache.GetVersion([new SlangModule("Tests/Paint", Path, Text)]);
        CompiledShader kept = new() { EntryPoint = "main", Spirv = new byte[] { 1, 2, 3, 4 } };
        run.Wait(WriteAsync(run.Get<AssetCache>(), key, version, kept));

        Result<CompiledShader> compiled = Compile(run, entry);

        Assert.Equal([1, 2, 3, 4], compiled.Value?.Spirv.ToArray());
    }

    [Fact]
    public void AReflectionOfAShaderThatIsNotAnAssetFails()
    {
        using TestRun run = new(Registration.Register);

        Result<ImmutableArray<ShaderField>> fields = run.Wait(
            run.Get<IShaderCompiler>()
                .ReflectAsync(new(new AssetHandle<Shader>(9), "Sand"), TestContext.Current.CancellationToken)
        );

        Assert.Equal("the shader 9 is not an asset.", fields.Error);
    }

    private static ShaderEntry CreateEntry(ulong module) =>
        new()
        {
            Module = new AssetHandle<Shader>(module),
            Name = "Draw",
            Stage = ShaderStage.Pixel,
        };

    private static Result<CompiledShader> Compile(TestRun run, ShaderEntry entry) =>
        run.Wait(run.Get<IShaderCompiler>().CompileAsync(entry, TestContext.Current.CancellationToken));

    private static async Task<bool> WriteAsync(AssetCache cache, ulong key, ulong version, CompiledShader shader)
    {
        await cache.WriteAsync(key, version, shader, new ShaderCache(), CancellationToken.None).ConfigureAwait(false);

        return true;
    }
}
