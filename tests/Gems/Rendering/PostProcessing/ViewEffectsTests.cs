using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Media;
using Xunit;

namespace Magic.PostProcessing.Tests;

/// <summary>
/// What a gem asks of the effects of a view: the values of a camera effect, and the rows of a point effect.
/// </summary>
public sealed class ViewEffectsTests
{
    private static readonly AssetHandle<Shader> _fog = new(1);

    private static readonly AssetHandle<Shader> _rain = new(2);

    [Fact]
    public void AnAskForACameraEffectGivesItsOwnValues()
    {
        ViewCameraEffects effects = CreateCameraEffects();

        effects.TryGet(_rain, out float values, out _);

        Assert.Equal(5, values);
    }

    [Fact]
    public void AnAskForACameraEffectGivesItsWeight()
    {
        ViewCameraEffects effects = CreateCameraEffects();

        effects.TryGet(_rain, out float _, out float weight);

        Assert.Equal(0.75f, weight);
    }

    [Fact]
    public void ACameraEffectThatNoVolumeHasIsNotFound()
    {
        ViewCameraEffects effects = CreateCameraEffects();

        bool isFound = effects.TryGet(new AssetHandle<Shader>(3), out float _, out _);

        Assert.False(isFound);
    }

    [Fact]
    public void ACameraEffectWithFewerParamsThanTheAskIsNotFound()
    {
        ViewCameraEffects effects = CreateCameraEffects();

        bool isFound = effects.TryGet(_rain, out (float, float) _, out _);

        Assert.False(isFound);
    }

    [Fact]
    public void AnAskForAPointEffectGivesTheRangeOfItsRows()
    {
        GpuBuffer rows = new(9);
        ViewPointEffects effects = new(rows, [_fog.Id, _rain.Id, _rain.Id, 8]);

        GpuPointEffects found = effects.Find(_rain);

        Assert.Equal((rows, 1u, 2u), (found.Rows, found.First, found.Count));
    }

    [Fact]
    public void APointEffectThatNoVolumeHasHasNoRows()
    {
        ViewPointEffects effects = new(new GpuBuffer(9), [_fog.Id]);

        GpuPointEffects found = effects.Find(_rain);

        Assert.Equal(0u, found.Count);
    }

    [Fact]
    public void AnEffectThatIsNoAssetDoesNotFindTheRowsOfTheAmbiances()
    {
        ViewPointEffects effects = new(new GpuBuffer(9), [ViewPointEffects.AmbianceRows]);

        GpuPointEffects found = effects.Find(AssetHandle<Shader>.None);

        Assert.Equal(0u, found.Count);
    }

    // The fog with the value 4 in the first row of params, and the rain with the value 5 in the last 4 bytes.
    private static ViewCameraEffects CreateCameraEffects() =>
        new(
            new GpuBuffer(9),
            [
                new CameraEffect(new ShaderTypeArgument(_fog, "Fog"), false, 1, 0),
                new CameraEffect(new ShaderTypeArgument(_rain, "Rain"), false, 0.75f, 16),
            ],
            [.. MemoryMarshal.AsBytes<float>([4, 0, 0, 0, 5])]
        );
}
