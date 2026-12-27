using System.Drawing;
using System.Numerics;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.Graphics.Gpu;

/// <summary>
/// Bakes the occlusion of each vertex (<see cref="Vertex.Occlusion"/>) of each porous mesh, such as a tree's crown, on
/// the GPU, with the material of the mesh's first instance (<c>Shading/Occlusion.slang</c>).
/// </summary>
/// <remarks>
/// <para>
/// Source: the ambient occlusion bake of BNAO (Felix Westin, https://github.com/Fewes/BNAO), commit
/// bb5dc55fd7fe456dbbb87e82af08938eedb429ce, MIT. The notice is in <c>THIRD-PARTY-NOTICES.md</c> of the shaders of
/// Core.
/// </para>
/// <para>
/// Without it, a leaf deep in a crown is as bright as a leaf on its outside. The holes of a masked material let the
/// sky through, so the gaps between the needles of a fir let light into the crown. A mesh is baked when it comes into
/// the pool, one mesh at a time, and the vertex keeps the value: each draw of the mesh reads the same vertices, and a
/// gem that bakes something of the mesh from its vertices waits for it (<see cref="GpuWorld.IsOcclusionPending"/>).
/// Other meshes get none: the screen's ambient occlusion darkens them.
/// </para>
/// <para>
/// A bake takes two frames: one draws the views of the mesh, and the next writes the vertices from them. The provider
/// leaves a draw out while its pipeline builds, and only the frame after knows it. The vertices would take from views
/// with no surface that nothing hides the sky.
/// </para>
/// </remarks>
internal sealed class OcclusionBaker
{
    // The views along each side of the depth atlas. BNAO's default is 1024 directions; a vertex sees half of them, so
    // 256 give each vertex 128, 4 times the rays of a vertex of the bake that came before this one.
    private const int Sides = 16;

    // The texels along each side of one view: a needle of a fir is about one texel wide.
    private const int ViewTexels = 128;

    private const int AtlasTexels = Sides * ViewTexels;

    private readonly ShaderEntry _vertex;

    private readonly ShaderEntry _pixel;

    private readonly ShaderEntry _maskedPixel;

    private readonly ShaderEntry _compute;

    // The version of the load of each mesh whose occlusion is baked, by the index of the mesh. A mesh that loads
    // into the index gets another version, and so does one whose material changed, so each is baked again.
    private readonly Dictionary<int, uint> _baked = [];

    // Whether each mesh waits for its occlusion, by the index of the mesh: what Bake gives.
    private bool[] _pending = [];

    // How many meshes of _pending the last scan gave, and how many of them wait.
    private int _scannedCount;

    private int _pendingCount;

    // The versions of the meshes and of the instances at the last scan: the list changes only with them, or with a
    // bake.
    private (int Meshes, uint Instances)? _scannedAt;

    // Whether the bake's own shaders were built again at the last call. What they baked before is then old.
    private bool _isRebuilding;

    // Counts the times that the bake's own shaders were built again: views that the old ones drew are old too.
    private int _rebuildCount;

    internal OcclusionBaker(Assets assets)
    {
        _vertex = ShaderEntry.Create(assets, "Magic/Shading/Occlusion", "BakeOcclusionVertex", ShaderStage.Vertex);
        _pixel = ShaderEntry.Create(assets, "Magic/Shading/Occlusion", "BakeOcclusionPixel", ShaderStage.Pixel);
        _maskedPixel = ShaderEntry.Create(
            assets,
            "Magic/Shading/Occlusion",
            "BakeOcclusionMaskedPixel",
            ShaderStage.Pixel
        );
        _compute = ShaderEntry.Create(assets, "Magic/Shading/Occlusion", "BakeVertexOcclusion");
    }

    /// <summary>
    /// Goes on with the bake of the first mesh of <paramref name="world"/> whose occlusion is pending, in
    /// <see cref="RenderStage.Prepare"/>, and gives whether each mesh still waits for its occlusion, by the index of
    /// the mesh.
    /// </summary>
    /// <remarks>
    /// The list is good until the next call. While the bake's shaders build, no mesh is baked. When they are built
    /// again after their file changed, each mesh is baked again.
    /// </remarks>
    public ReadOnlyMemory<bool> Bake(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        if (_baked.Count > 0 || _pendingCount > 0)
            ForgetOld(graph.GetState(_vertex, _pixel, _compute));

        (int, uint) versions = (world.MeshesVersion, world.InstancesVersion);
        if (_pendingCount == 0 && _scannedAt == versions)
            return _pending.AsMemory(0, _scannedCount);

        if (graph.IsReady(frame, _vertex, _pixel, _compute))
            BakeNext(frame, graph, world);

        _scannedCount = Math.Min(world.MeshUses.Length, world.MeshList.Length);
        if (_pending.Length < _scannedCount)
            _pending = new bool[(int)BitOperations.RoundUpToPowerOf2((uint)_scannedCount)];

        _pendingCount = 0;
        for (int mesh = 0; mesh < _scannedCount; mesh++)
        {
            _pending[mesh] = IsPending(world, mesh);
            if (_pending[mesh])
                _pendingCount++;
        }

        _scannedAt = versions;

        return _pending.AsMemory(0, _scannedCount);
    }

    // Forgets what is baked once the bake's own shaders, which have the state shaders, are built again.
    private void ForgetOld(GpuState shaders)
    {
        if (shaders == GpuState.Reloading)
            _isRebuilding = true;
        else if (shaders == GpuState.Ready && _isRebuilding)
        {
            _isRebuilding = false;
            _rebuildCount++;
            _baked.Clear();
            _scannedAt = null;
        }
    }

    // Whether mesh gets occlusion and does not have it yet.
    private bool IsPending(in GpuWorld world, int mesh)
    {
        MeshUse use = world.MeshUses.Span[mesh];
        if (use.InstanceCount == 0 || (use.Flags & InstanceBits.Porous) == 0)
            return false;

        if (world.Batches.Span[use.Batch].Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
            return false;

        return !_baked.TryGetValue(mesh, out uint version) || version != world.MeshList.Span[mesh].Version;
    }

    // Goes on with the bake of the first mesh whose occlusion is pending.
    private void BakeNext(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        ReadOnlySpan<MeshUse> uses = world.MeshUses.Span;
        ReadOnlySpan<DrawBatch> batches = world.Batches.Span;
        for (int mesh = 0; mesh < uses.Length && mesh < world.MeshList.Length; mesh++)
        {
            if (!IsPending(world, mesh))
                continue;

            DrawBatch batch = batches[uses[mesh].Batch];
            ShaderEntry pixel =
                batch.Phase == BatchPhase.Masked ? _maskedPixel with { TypeArguments = [batch.Material] } : _pixel;
            GpuState state = graph.GetState(pixel);
            if (state == GpuState.Failed)
            {
                // The mesh draws with no occlusion, and the meshes after it still bake.
                frame.Fail(
                    RenderFailureKind.Shader,
                    "A mesh's occlusion was not baked",
                    "its bake shader did not build."
                );

                continue;
            }

            // Also while the shader builds again: what was built before would bake the material as it was, and the
            // mesh keeps its occlusion.
            if (state != GpuState.Ready)
                return;

            if (BakeMesh(frame, graph, world, mesh, pixel))
                _baked[mesh] = world.MeshList.Span[mesh].Version;

            return;
        }
    }

    // Records the part of the bake of one mesh that comes next: one draw of the mesh into each view's tile of the depth
    // atlas, or, once the atlas holds them, the pass that writes the occlusion of each of its vertices.
    // Returns: Whether it recorded the pass that writes the vertices, which ends the bake.
    private bool BakeMesh(
        in RenderFrame frame,
        RenderGraph graph,
        in GpuWorld world,
        int meshIndex,
        in ShaderEntry pixel
    )
    {
        WorldMesh mesh = world.MeshList.Span[meshIndex];
        Kept<GpuTexture> views = graph.GetKept(
            frame,
            new TextureDescription(
                CoreResources.OcclusionBakeDepth,
                AtlasTexels,
                AtlasTexels,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled
            ),
            (meshIndex, mesh.Version, _rebuildCount)
        );
        GpuTexture depth = views.Resource;

        // The material reads the mesh's own space as the world, with the camera at its origin.
        GpuView view = GpuView.CreateStill(
            Matrix4x4.Identity,
            Matrix4x4.Identity,
            Matrix4x4.Identity,
            AtlasTexels,
            exposure: 1,
            frameCount: 0
        );
        GpuBuffer viewRow = graph.GetConstants(frame, CoreResources.OcclusionBakeView, view);
        BakeOcclusionConstants row = new()
        {
            View = viewRow.Id,
            World = world.Constants.Id,
            Instance = (uint)world.MeshUses.Span[meshIndex].FirstInstance,
            Sides = Sides,
            ViewTexels = ViewTexels,
            Depth = depth.Id,
        };
        GpuBuffer constants = graph.GetConstants(frame, CoreResources.BakeOcclusionConstants, row);
        if (frame.LacksResource)
            return false;

        if (!views.IsStale)
        {
            graph
                .Compute("Occlusion bake", _compute, new GpuConstants(constants.Id), RenderStage.Prepare)
                .Reads(constants, depth)
                .Reads(world.Constants)
                .Writes(world.Vertices)
                .DispatchOver(mesh.VertexCount, 1);

            return true;
        }

        Span<IndexedDraw> draws = new IndexedDraw[Sides * Sides];
        for (int direction = 0; direction < draws.Length; direction++)
        {
            draws[direction] = new IndexedDraw
            {
                Scissor = new Rectangle(
                    direction % Sides * ViewTexels,
                    direction / Sides * ViewTexels,
                    ViewTexels,
                    ViewTexels
                ),
                Constants = new GpuConstants(constants.Id, (uint)direction),
                IndexCount = (uint)mesh.IndexCount,
                FirstIndex = (uint)mesh.FirstIndex,
            };
        }

        graph
            .Draw(
                "Bake occlusion views",
                new DrawShaders(_vertex, pixel) { Depth = DepthMode.TestAndWrite, Cull = CullMode.None },
                new GpuRenderTargets
                {
                    Depth = new GpuTarget { Texture = depth, Load = TargetLoad.Clear },
                },
                new GpuConstants(constants.Id),
                RenderStage.Prepare
            )
            .Reads(constants, viewRow)
            .Reads(world.Constants)
            .DrawIndexed(world.Indices, draws);

        return false;
    }
}
