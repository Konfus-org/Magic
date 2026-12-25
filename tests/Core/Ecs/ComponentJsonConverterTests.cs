using System.Numerics;
using System.Text.Json;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs;

/// <summary>
/// A component of any type in a file: the name of its type, and its values.
/// </summary>
public sealed class ComponentJsonConverterTests
{
    [Fact]
    public void AComponentIsWrittenWithTheNameOfItsType()
    {
        IComponent component = new Transform { Position = new Vector3(1, 2, 3) };

        JsonElement written = Json.Write(component, typeof(IComponent)).Value;

        Assert.Equal(nameof(Transform), written.GetProperty("type").GetString());
    }

    [Fact]
    public void AComponentIsReadAsTheTypeThatItsNameGives()
    {
        IComponent component = new Transform { Position = new Vector3(1, 2, 3) };
        JsonElement written = Json.Write(component, typeof(IComponent)).Value;

        Result<object> read = Json.Read(written, typeof(IComponent));

        Assert.Equal(component, read.Value);
    }

    [Theory]
    [InlineData("""{ "type": "NoSuchComponent", "values": {} }""")]
    [InlineData("""{ "type": "Transform" }""")]
    [InlineData("""{ "values": {} }""")]
    [InlineData("""[]""")]
    public void AReadFailsForAValueThatNamesNoComponent(string json)
    {
        Result<object> read = Json.Read(JsonElement.Parse(json), typeof(IComponent));

        Assert.False(read.Ok);
    }
}
