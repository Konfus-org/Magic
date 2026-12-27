using Magic.DeferredRendering.Culling;
using Magic.Graphics.Worlds;
using Magic.Testing;

namespace Magic.DeferredRendering.Tests;

/// <summary>
/// The draw lists of a view, as the culling gives them, for the tests of what draws from them.
/// </summary>
public static class DrawListInputs
{
    public static DrawLists CreateDraws(this StepRun run, in GpuWorld world) =>
        new()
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
