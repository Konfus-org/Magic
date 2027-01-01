using System.Linq;
using System.Numerics;
using System.Text.Json;
using Magic.Ecs;
using Magic.Files;
using Magic.Gem;
using Magic.Media.Pipeline;
using Magic.Resources.Components;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Ecs;

/// <summary>
/// A component of any type in a file: the name of its type, and its values.
/// </summary>
public sealed class ComponentJsonConverterTests
{
    private const ulong TransformId = 7;

    [Fact]
    public void AComponentIsWrittenWithTheNameOfItsType()
    {
        JsonFormat json = CreateFormat();
        IComponent component = new Transform { Position = new Vector3(1, 2, 3) };

        JsonElement written = json.Write(component, typeof(IComponent)).Value;

        Assert.Equal(TransformId, written.GetProperty("id").GetUInt64());
    }

    [Fact]
    public void AComponentIsReadAsTheTypeThatItsNameGives()
    {
        JsonFormat json = CreateFormat();
        IComponent component = new Transform { Position = new Vector3(1, 2, 3) };
        JsonElement written = json.Write(component, typeof(IComponent)).Value;

        Result<object> read = json.Read(written, typeof(IComponent));

        Assert.Equal(component, read.Value);
    }

    [Theory]
    [InlineData("""{ "id": 8, "values": {} }""")]
    [InlineData("""{ "id": 7 }""")]
    [InlineData("""{ "values": {} }""")]
    [InlineData("""[]""")]
    public void AReadFailsForAValueThatNamesNoComponent(string json)
    {
        JsonFormat format = CreateFormat();

        Result<object> read = format.Read(JsonElement.Parse(json), typeof(IComponent));

        Assert.False(read.Ok);
    }

    // As a run makes it, over one component of Core.
    private static JsonFormat CreateFormat()
    {
        ComponentTypes types = new();
        _ = types.Register(
            GemRegistration
                .Create(App.CoreName, static gem => gem.Component(JsonTypes.Default.Transform))
                .ComponentTypes.Select(static type => (type, (ulong?)TransformId))
        );

        return new([JsonTypes.Default], new HandleRecords(), new ComponentJsonConverter(types));
    }
}
