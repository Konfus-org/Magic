using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;

namespace Magic.Testing;

/// <summary>
/// What the renderer gem gives the features of the other rendering gems, for the tests of those features.
/// </summary>
public static class SurfaceInputs
{
    /// <summary>
    /// Makes the surfaces of <paramref name="view"/>, each kind of data in a texture of its own.
    /// </summary>
    public static GBuffer CreateGBuffer(this RenderTestRun run, in RenderView view)
    {
        ArgumentNullException.ThrowIfNull(run);
        GpuTexture final = run.CreateTexture("Final", view.Size);
        GpuTexture normal = run.CreateTexture("Normal", view.Size);
        GpuTexture albedo = run.CreateTexture("Albedo", view.Size);
        GpuTexture metalness = run.CreateTexture("Metalness", view.Size);
        GpuTexture emissive = run.CreateTexture("Emissive", view.Size);
        GpuTexture motion = run.CreateTexture("Motion", view.Size);

        return new GBuffer
        {
            View = view,
            Final = final,
            FinalTargets = [new GpuTarget { Texture = final }],
            Normal = normal,
            Albedo = albedo,
            Metalness = metalness,
            Emissive = emissive,
            Motion = motion,
            Constants = run.CreateBuffer("G-buffer"),
            KeptSurfaceTargets =
            [
                new GpuTarget { Texture = normal },
                new GpuTarget { Texture = albedo },
                new GpuTarget { Texture = metalness },
                new GpuTarget { Texture = emissive },
                new GpuTarget { Texture = motion },
            ],
        };
    }

    /// <summary>
    /// Makes the draw lists of a view of <paramref name="world"/>, with the list of one caster view and the lists of
    /// the auxiliary views after it.
    /// </summary>
    public static DrawLists CreateDraws(this RenderTestRun run, in GpuWorld world)
    {
        ArgumentNullException.ThrowIfNull(run);

        return new DrawLists
        {
            Arguments = run.CreateBuffer("Arguments"),
            Counts = run.CreateBuffer("Counts"),
            Slots = run.CreateBuffer("Slots"),
            Indices = world.Indices,
            DrawCount = world.DrawCount,
            BatchCount = world.Batches.Length,
            FirstAuxiliaryList = DrawLists.FirstCasterList + 1,
            ProxyArguments = run.CreateBuffer("Proxy arguments"),
            ProxyCounts = run.CreateBuffer("Proxy counts"),
        };
    }
}
