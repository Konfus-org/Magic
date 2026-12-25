using System.Numerics;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Graphics.Output;
using Magic.Testing;
using Magic.Worlds;
using Xunit;

namespace Magic.Cli.Tests.Commands;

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

        cli.Enter("set Rendering.Output.ColorBits many");

        Assert.Equal(8, cli.Run.Get<OutputSettings>().ColorBits);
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
}
