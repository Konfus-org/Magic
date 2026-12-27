using System.Linq;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Testing;
using Xunit;

namespace Magic.Tests.Graphics.Graph;

/// <summary>
/// What a gem says of a compute pass, as the provider gets it.
/// </summary>
public sealed class ComputePassTests
{
    private static readonly ShaderEntry _shader = new()
    {
        Module = new AssetHandle<Shader>(1),
        Name = "Fill",
        Stage = ShaderStage.Compute,
    };

    private static readonly GpuConstants _constants = new(1);

    [Fact]
    public void ADispatchHasItsGroups()
    {
        using StepRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");

        Begin(run).Writes(rows).Dispatch(3, 4, 5);

        GpuCommand command = Assert.Single(run.Present()).LastCommand;
        Assert.Equal((GpuCommandKind.Dispatch, 3u, 4u, 5u), (command.Kind, command.X, command.Y, command.Z));
    }

    [Fact]
    public void ADispatchOverPixelsHasThePixels()
    {
        using StepRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");

        Begin(run).Writes(rows).DispatchOver(65, 33);

        GpuCommand command = Assert.Single(run.Present()).LastCommand;
        Assert.Equal((GpuCommandKind.DispatchThreads, 65u, 33u, 1u), (command.Kind, command.X, command.Y, command.Z));
    }

    [Fact]
    public void AnIndirectDispatchUsesTheBufferOfItsGroups()
    {
        using StepRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");
        GpuBuffer groups = run.CreateBuffer("Groups");

        Begin(run).Writes(rows).DispatchIndirect(groups, 24);

        GpuPass pass = Assert.Single(run.Present());
        Assert.True(pass.Has(groups, GpuAccess.Indirect));
        Assert.Equal((groups.Id, 24ul), (pass.LastCommand.Id, pass.LastCommand.Offset));
    }

    [Fact]
    public void AUseOfOneLevelNamesTheLevel()
    {
        using StepRun run = new();
        GpuTexture texture = run.CreateTexture("Pyramid", new(64, 64));

        Begin(run).Reads(texture, 2).Writes(texture, 3).Dispatch(1);

        GpuPass pass = Assert.Single(run.Present());
        Assert.Equal(
            [(GpuAccess.ShaderRead, 2), (GpuAccess.ShaderWrite, 3)],
            pass.Uses.ToArray().Select(static use => (use.Access, use.Level))
        );
    }

    [Fact]
    public void AResourceThatIsNoneIsNotUsed()
    {
        using StepRun run = new();
        GpuBuffer rows = run.CreateBuffer("Rows");

        Begin(run).Reads(GpuTexture.None).Writes(rows).Dispatch(1);

        Assert.Equal([rows.Id], Assert.Single(run.Present()).Uses.ToArray().Select(static use => use.Id));
    }

    private static ComputePass Begin(StepRun run) => run.Graph.Compute("Fill", _shader, _constants, RenderStage.Output);
}
