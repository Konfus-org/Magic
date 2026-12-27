using System.Buffers;
using System.Collections.Immutable;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Utils;
using Xunit;

namespace Magic.SlangShaderCompiler.Tests;

/// <summary>
/// The entries of the compiled shaders in the cache: the key of each, the version that makes it dirty, and its bytes.
/// </summary>
public sealed class ShaderCacheTests
{
    [Fact]
    public void ACompiledShaderComesBackFromItsBytes()
    {
        CompiledShader shader = CreateShader();

        Result<CompiledShader> read = new ShaderCache().Read(Write(shader));

        Assert.Equal((shader.EntryPoint, shader.GroupSize), (read.Value?.EntryPoint, read.Value?.GroupSize));
        Assert.Equal(shader.Spirv.ToArray(), read.Value?.Spirv.ToArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-7L)]
    [InlineData(0L)]
    public void AReflectionComesBackFromItsBytes(long? constant)
    {
        IAssetCacheFormat<Reflection> format = new ShaderCache();
        ImmutableArray<ShaderField> fields = [new("color", 0, 16, "Paint"), new("größe", 16, 4, "")];
        ArrayBufferWriter<byte> bytes = new();
        format.Write(new Reflection(fields, constant), bytes);

        Result<Reflection> read = format.Read(bytes.WrittenSpan);

        Assert.Equal(constant, read.Value.Constant);
        Assert.Equal(fields, read.Value.Fields);
    }

    [Theory]
    [InlineData("Water.slang", "Draw", ShaderStage.Pixel, "Sand", ShaderOptimization.High)]
    [InlineData("Paint.slang", "Fill", ShaderStage.Pixel, "Sand", ShaderOptimization.High)]
    [InlineData("Paint.slang", "Draw", ShaderStage.Vertex, "Sand", ShaderOptimization.High)]
    [InlineData("Paint.slang", "Draw", ShaderStage.Pixel, "Rock", ShaderOptimization.High)]
    [InlineData("Paint.slang", "Draw", ShaderStage.Pixel, "Sand", ShaderOptimization.None)]
    public void EachPartOfAShaderGivesItAnotherKey(
        string path,
        string name,
        ShaderStage stage,
        string argument,
        ShaderOptimization optimization
    )
    {
        ulong first = GetKey("Paint.slang", "Draw", ShaderStage.Pixel, "Sand", ShaderOptimization.High);

        ulong second = GetKey(path, name, stage, argument, optimization);

        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData("Water.slang", "Sand", "Count")]
    [InlineData("Paint.slang", "Rock", "Count")]
    [InlineData("Paint.slang", "Sand", "Size")]
    [InlineData("Paint.slang", "SandC", "ount")]
    public void EachPartOfAReflectionGivesItAnotherKey(string path, string type, string constant)
    {
        ulong first = ShaderCache.GetReflectionKey("Paint.slang", "Sand", "Count");

        ulong second = ShaderCache.GetReflectionKey(path, type, constant);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AnEditOfAnImportMakesTheShaderDirty()
    {
        SlangModule paint = new("Paint", "Paint.slang", "import Lib;");
        ulong first = ShaderCache.GetVersion([new SlangModule("Lib", "Lib.slang", "int a;"), paint]);

        ulong second = ShaderCache.GetVersion([new SlangModule("Lib", "Lib.slang", "int b;"), paint]);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void ALongModuleCountsToItsEnd()
    {
        string text = new('ä', 5000);
        ulong first = ShaderCache.GetVersion([new SlangModule("Lib", "Lib.slang", text + "a")]);

        ulong second = ShaderCache.GetVersion([new SlangModule("Lib", "Lib.slang", text + "b")]);

        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(18)]
    public void BytesOfAShaderThatAreCutShortThrow(int length)
    {
        byte[] bytes = Write(CreateShader())[..length];

        // The caches take a throw as an entry to make again.
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShaderCache().Read(bytes));
    }

    private static CompiledShader CreateShader() =>
        new()
        {
            EntryPoint = "main",
            GroupSize = (8, 4, 2),
            Spirv = new byte[] { 3, 2, 35, 7 },
        };

    private static byte[] Write(CompiledShader shader)
    {
        ArrayBufferWriter<byte> bytes = new();
        new ShaderCache().Write(shader, bytes);

        return bytes.WrittenSpan.ToArray();
    }

    private static ulong GetKey(
        string path,
        string name,
        ShaderStage stage,
        string argument,
        ShaderOptimization optimization
    ) =>
        ShaderCache.GetKey(
            path,
            new ShaderEntry
            {
                Module = new AssetHandle<Shader>(1),
                Name = name,
                Stage = stage,
            },
            [("Materials.slang", argument)],
            optimization
        );
}
