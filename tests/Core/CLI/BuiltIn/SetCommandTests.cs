using System.Drawing;
using System.Numerics;
using System.Text.Json.Nodes;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.CLI.BuiltIn;

/// <summary>
/// <c>set</c> writes a setting, or a value of each entity that its path names.
/// </summary>
public sealed class SetCommandTests
{
    [Fact]
    public void SetWritesASettingByItsKey()
    {
        using CliRun cli = new();

        cli.Enter("set Rendering.Output.ColorBits 5");

        Assert.Equal(5, cli.Run.Get<OutputSettings>().ColorBits);
    }

    [Fact]
    public void SetLeavesASettingWhenItsValueIsNotOfItsType()
    {
        using CliRun cli = new();
        cli.Run.Get<OutputSettings>().ColorBits = 5;

        cli.Enter("set Rendering.Output.ColorBits many");

        Assert.Equal(5, cli.Run.Get<OutputSettings>().ColorBits);
    }

    [Fact]
    public void SetWritesAMemberOfAComponentOfTheEntityWithTheId()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        Entity entity = world.Create([new Transform()]);

        cli.Enter($"set {entity.Id}.Transform.Position 1 2 3");

        Assert.Equal(new Vector3(1, 2, 3), world.Get<Transform>(entity).Position);
    }

    [Fact]
    public void SetWritesOnlyTheEntityThatItsPathNames()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        Entity named = world.Create([new Transform()]);
        Entity other = world.Create([new Transform()]);

        cli.Enter($"set {named.Id}.Transform.Position 1 2 3");

        Assert.Equal(Vector3.Zero, world.Get<Transform>(other).Position);
    }

    [Fact]
    public void SetWritesAParamOfAMaterial()
    {
        using CliRun cli = new();
        Material carpet = LoadCarpet(cli.Run);

        cli.Enter("""set Tests/Carpet.mat.params.color '{"r":0.5}'""");

        Assert.Equal(0.5f, carpet.Params["color"].R);
    }

    [Fact]
    public void SetAddsAParamThatTheShaderHas()
    {
        using CliRun cli = new(gem => gem.Provides<IShaderCompiler>(static _ => new FakeShaderCompiler()));
        Material carpet = LoadCarpet(cli.Run);

        cli.Enter("""set Tests/Carpet.mat.params.Tint '{"r":0.5}'""");

        Assert.Equal(0.5f, carpet.Params["Tint"].R);
    }

    [Fact]
    public void SetAddsNoParamThatTheShaderDoesNotHave()
    {
        using CliRun cli = new(gem => gem.Provides<IShaderCompiler>(static _ => new FakeShaderCompiler()));
        Material carpet = LoadCarpet(cli.Run);

        cli.Enter("""set Tests/Carpet.mat.params.tint '{"r":0.5}'""");

        Assert.False(carpet.Params.ContainsKey("tint"));
    }

    [Theory]
    [InlineData("red")]
    [InlineData("0.5")]
    [InlineData("null")]
    [InlineData("""'{"red":0.5}'""")]
    public void SetLeavesAParamWhenItsValueIsNotAParam(string value)
    {
        using CliRun cli = new();
        Material carpet = LoadCarpet(cli.Run);

        cli.Enter($"set Tests/Carpet.mat.params.color {value}");

        Assert.Equal(1, carpet.Params["color"].R);
    }

    [Fact]
    public void AChangedAssetIsHeldUntilAnExportWritesIt()
    {
        using CliRun cli = new();
        LoadCarpet(cli.Run);
        cli.Enter("""set Tests/Carpet.mat.params.color '{"r":0.5}'""");

        cli.Enter("export Tests/Carpet.mat");

        JsonNode? file = JsonNode.Parse(cli.Run.Files.ReadBytes("Tests/Carpet.mat").Value);
        Assert.Equal(0.5f, (float?)file?["params"]?["color"]?["r"]);
    }

    [Fact]
    public void SetReplacesAllParamsOfAMaterial()
    {
        using CliRun cli = new();
        Material carpet = LoadCarpet(cli.Run);

        cli.Enter("""set Tests/Carpet.mat.params '{"size":{"x":2}}'""");

        Assert.Equal(["size"], carpet.Params.Keys);
    }

    [Fact]
    public void SetWritesAMemberOfAMaterial()
    {
        using CliRun cli = new();
        Material carpet = LoadCarpet(cli.Run);

        cli.Enter("set Tests/Carpet.mat.transparency masked");

        Assert.Equal(Transparency.Masked, carpet.Transparency);
    }

    [Fact]
    public void SetWritesASettingOfTwoNumbers()
    {
        using CliRun cli = new();

        cli.Enter("set Rendering.Resolution 2560 1440");

        Assert.Equal(new Size(2560, 1440), cli.Run.Get<ViewSettings>().Resolution);
    }

    [Fact]
    public void SetWritesAMemberByItsInitialsOnTheEntityWithTheTag()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        Entity player = CreatePlayer(world);

        cli.Enter("set player.camera.fov 100");

        Assert.Equal(100, world.Get<Camera>(player).FieldOfView);
    }

    [Fact]
    public void SetWritesAWholeComponentFromItsJson()
    {
        using CliRun cli = new();
        World world = cli.Run.Get<World>();
        Entity player = CreatePlayer(world);

        cli.Enter("""set player.camera '{"fieldOfView":70}'""");

        Assert.Equal(70, world.Get<Camera>(player).FieldOfView);
    }

    [Theory]
    [InlineData("set Rendering.Fog 5")]
    [InlineData("set Rendering.Output.ColorBits many")]
    public void SetOfWhatIsNotThereOrNoValueFailsWithItsPath(string line)
    {
        using CliRun cli = new();

        cli.Enter(line);

        Assert.Contains(line.Split(' ')[1], Assert.Single(cli.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AChangedAssetIsLetGoWhenItsFileChanges()
    {
        using CliRun cli = new();
        LoadCarpet(cli.Run);
        cli.Enter("""set Tests/Carpet.mat.params.color '{"r":0.5}'""");

        cli.Run.WriteAsset<Material>("Carpet.mat", 7, """{"shader":{"id":9},"params":{"color":{"r":0.25}}}""");
        cli.Enter("export Tests/Carpet.mat Out/Carpet.mat");

        JsonNode? file = JsonNode.Parse(cli.Run.Files.ReadBytes("Out/Carpet.mat").Value);
        Assert.Equal(0.25f, (float?)file?["params"]?["color"]?["r"]);
    }

    // The material of a file that sets the color of its shader. No file holds the shader.
    private static Material LoadCarpet(TestRun run)
    {
        AssetHandle<Material> carpet = run.WriteAsset<Material>(
            "Carpet.mat",
            7,
            """{"shader":{"id":9},"params":{"color":{"r":1}}}"""
        );

        return run.Wait(run.Get<Assets>().LoadAsync(carpet, null, CancellationToken.None)).Value
            ?? throw new InvalidOperationException("The carpet did not load.");
    }

    private static Entity CreatePlayer(World world)
    {
        Tags tags = default;
        tags.Add(Tag.Player);

        return world.Create([new Camera(), tags]);
    }
}
