using Magic.Graphics.Shaders;
using Magic.Media;
using Xunit;

namespace Magic.Tests.Graphics.Shaders;

/// <summary>
/// The equality of the entries of shaders, by which the provider finds a shader that it built.
/// </summary>
public sealed class ShaderEntryTests
{
    [Fact]
    public void EntriesWithEqualArgumentsInOtherArraysAreEqual()
    {
        ShaderEntry first = Create("Draw", "Sand");

        ShaderEntry second = Create("Draw", "Sand");

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Theory]
    [InlineData("Draw", "Rock")]
    [InlineData("Fill", "Sand")]
    public void AnotherNameOrArgumentIsAnotherEntry(string name, string type)
    {
        ShaderEntry first = Create("Draw", "Sand");

        ShaderEntry second = Create(name, type);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AnEntryWithNoArgumentIsNotTheEntryWithOne()
    {
        ShaderEntry first = Create("Draw", "Sand");

        ShaderEntry second = first with { TypeArguments = [] };

        Assert.NotEqual(first, second);
    }

    private static ShaderEntry Create(string name, string type) =>
        new()
        {
            Module = new AssetHandle<Shader>(1),
            Name = name,
            Stage = ShaderStage.Pixel,
            TypeArguments = [new ShaderTypeArgument(new AssetHandle<Shader>(2), type)],
        };
}
