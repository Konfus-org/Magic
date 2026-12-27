using Magic.DeferredRendering;
using Magic.DeferredRendering.Culling;
using Magic.Graphics.Api;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;

namespace Magic.Testing;

/// <summary>
/// What the renderer gem gives the steps of the other rendering gems, for the tests of those steps.
/// </summary>
public static class SurfaceInputs
{
    /// <summary>
    /// Makes the surfaces of <paramref name="view"/>, each kind of data in a texture of its own.
    /// </summary>
    public static GBuffer CreateGBuffer(this StepRun run, in RenderView view)
    {
        ArgumentNullException.ThrowIfNull(run);
        GpuTexture final = run.CreateTexture("Final", view.Size);

        return new GBuffer
        {
            View = view,
            Final = final,
            FinalTargets = [new GpuTarget { Texture = final }],
            Normal = run.CreateTexture("Normal", view.Size),
            Albedo = run.CreateTexture("Albedo", view.Size),
            Metalness = run.CreateTexture("Metalness", view.Size),
            Emissive = run.CreateTexture("Emissive", view.Size),
            Motion = run.CreateTexture("Motion", view.Size),
            Constants = run.CreateBuffer("G-buffer"),
        };
    }

    /// <summary>
    /// Makes the draw lists of a view of <paramref name="world"/>, with the list of one caster view and the lists of
    /// the auxiliary views after it.
    /// </summary>
    public static DrawLists CreateDraws(this StepRun run, in GpuWorld world)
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
