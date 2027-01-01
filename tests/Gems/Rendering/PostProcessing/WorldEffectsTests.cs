using System.Linq;
using System.Numerics;
using Magic.Ecs.Components;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;
using PostProcessingComponent = Magic.Resources.Components.PostProcessing;

namespace Magic.PostProcessing.Tests;

/// <summary>
/// The effects of all the volumes of the world, split into camera effects and point effects by what their shaders
/// implement, each with the highest priority last.
/// </summary>
public sealed class WorldEffectsTests
{
    private const ulong Fog = 1;

    [Fact]
    public void AnEffectWithNoContractIsACameraEffect()
    {
        using StepRun run = CreateRun();
        run.Get<World>().Entities.Create([CreateEffects()]);

        WorldEffects effects = Settle(run);

        VolumeEffects.Row row = Assert.Single(effects.CameraRows);
        Assert.Equal((Fog + 10, false), (row.Shader, row.IsPixel));
    }

    [Fact]
    public void AnEffectWithThePixelContractIsAPixelEffect()
    {
        using StepRun run = CreateRun();
        run.Compiler.Contracts[string.Empty] = Result.Success("IPixelEffect");
        run.Get<World>().Entities.Create([CreateEffects()]);

        WorldEffects effects = Settle(run);

        Assert.True(Assert.Single(effects.CameraRows).IsPixel);
    }

    [Fact]
    public void AnEffectWithThePointContractIsAPointEffect()
    {
        using StepRun run = CreateRun();
        run.Compiler.Contracts[string.Empty] = Result.Success("IPointEffect");
        run.Get<World>().Entities.Create([CreateEffects()]);

        WorldEffects effects = Settle(run);

        Assert.Equal(Fog + 10, Assert.Single(effects.PointRows).Shader);
    }

    [Fact]
    public void AnEffectWhoseContractIsNotKnownFailsTheFrame()
    {
        using StepRun run = CreateRun();
        run.Compiler.Contracts[string.Empty] = Result.Failure("The module does not parse.");
        run.Get<World>().Entities.Create([CreateEffects()]);
        VolumeEffects part = Create(run);
        RenderFrame frame = default;

        run.UpdateUntil(() =>
        {
            frame = run.BeginFrame();
            run.UpdateMaterials(frame);
            part.RenderWorld(frame, run.Graph, CreateWorld(run));
            run.Present();

            return !frame.Failures.IsEmpty;
        });

        Assert.Equal([(RenderFailureKind.Shader, "The contracts of the effect  are not known")], frame.Failures);
    }

    [Fact]
    public void APointEffectWithTooManyParamsDoesNotApply()
    {
        using StepRun run = CreateRun();
        run.Compiler.Contracts[string.Empty] = Result.Success("IPointEffect");
        run.Compiler.Fields[string.Empty] = [new ShaderField("Tint", 0, 80, string.Empty)];
        run.Get<World>().Entities.Create([CreateEffects()]);
        VolumeEffects part = Create(run);

        run.UpdateUntil(() =>
        {
            RenderWorld(run, part);

            return run.Lines.Any(static line => line.Contains("params of 80 bytes", StringComparison.Ordinal));
        });

        WorldEffects effects = RenderWorld(run, part);

        Assert.Empty(effects.PointRows);
    }

    [Fact]
    public void TheVolumeOfTheHighestPriorityIsLast()
    {
        using StepRun run = CreateRun();
        run.Get<World>().Entities.Create([CreateAmbiance(3), new Volume { Priority = 2 }, new Transform()]);
        run.Get<World>().Entities.Create([CreateAmbiance(1), new Volume { Priority = -1 }, new Transform()]);
        run.Get<World>().Entities.Create([CreateAmbiance(2), new Volume { Priority = 1 }, new Transform()]);

        WorldEffects effects = RenderWorld(run, Create(run));

        Assert.Equal([1f, 2f, 3f], effects.PointRows.Select(static row => row.Ambiance.Luminance));
    }

    [Fact]
    public void AnAmbianceWhoseVolumeHasNoSizeDoesNotApply()
    {
        using StepRun run = CreateRun();
        run.Get<World>().Entities.Create([CreateAmbiance(1), new Volume(), new Transform { Scale = Vector3.Zero }]);

        WorldEffects effects = RenderWorld(run, Create(run));

        Assert.Empty(effects.PointRows);
    }

    // A run with the material of an effect.
    private static StepRun CreateRun() =>
        new(
            [new TestAsset("Fog.fog", Fog, nameof(Material))],
            FakeEcs.Register,
            static gem =>
                gem.Provides(static _ => new FixedImporter<Material>(
                    ".fog",
                    new Material { Shader = new AssetHandle<Shader>(Fog + 10) }
                ))
        );

    private static VolumeEffects Create(StepRun run) => new(run.Materials, run.Compiler, run.Assets, run.Log);

    private static PostProcessingComponent CreateEffects()
    {
        PostProcessingComponent effects = new();
        effects.Effects[0] = new MaterialInstance { Handle = new AssetHandle<Material>(Fog) };

        return effects;
    }

    private static Ambiance CreateAmbiance(float luminance) => new() { Luminance = luminance };

    private static GpuWorld CreateWorld(StepRun run) => run.CreateWorld() with { Frame = run.CreateWorldFrame() };

    // The effects of the world once the material and its shader have loaded.
    private static WorldEffects Settle(StepRun run)
    {
        VolumeEffects part = Create(run);
        WorldEffects effects = default;
        run.UpdateUntil(() =>
        {
            effects = RenderWorld(run, part);

            return effects.CameraRows.Count + effects.PointRows.Count > 0;
        });

        return effects;
    }

    private static WorldEffects RenderWorld(StepRun run, VolumeEffects part)
    {
        RenderFrame frame = run.BeginFrame();
        run.UpdateMaterials(frame);
        WorldEffects? effects = part.RenderWorld(frame, run.Graph, CreateWorld(run));
        run.Present();

        return effects ?? throw new InvalidOperationException("The step gave no effects.");
    }
}
