using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.ForwardRendering;

/// <summary>
/// The targets of a view: the prepass's depth, normal and motion, the lit picture, and the copy of the opaque picture
/// that glass refracts.
/// </summary>
internal readonly record struct ViewTextures(
    GpuTexture Depth,
    GpuTexture Normals,
    GpuTexture Motion,
    GpuTexture DeferredBase,
    GpuTexture DeferredProperties,
    GpuTexture Color,
    GpuTexture Background,
    GpuTexture BackgroundDepth
);

/// <summary>
/// The passes that draw a view: Bevy's prepass, its opaque, transmissive and transparent phases, each batch with its
/// material shader.
/// </summary>
/// <remarks>
/// Each batch is one pass of indirect draws, with the draws that the culling kept. The opaque and masked batches draw
/// in the prepass, early and late, and in the opaque pass. The transmissive batches draw over a copy of the opaque
/// picture, which they refract, and the transparent batches blend over the picture. Render thread.
/// </remarks>
internal sealed class Passes(AssetManager assets, IGraphicsApi gpu)
{
    /// <summary>
    /// The bit of a draw's first instance that names an instance itself, <c>DIRECT_INSTANCE_BIT</c> in
    /// <c>ForwardRendering/Mesh.slang</c>.
    /// </summary>
    private const uint DirectInstanceBit = 0x80000000;

    private static readonly Comparison<SortedItem> _compareSorted = CompareSorted;

    private readonly ShaderEntry _contactShadows = PassShaders.GetEntry(
        assets,
        "ForwardRendering/ContactShadows",
        "cs_contact_shadows"
    );

    private readonly ShaderEntry _meshVertex = PassShaders.GetEntry(
        assets,
        "ForwardRendering/Mesh",
        "DrawMeshVertex",
        ShaderStage.Vertex
    );

    private readonly Handle<Shader> _prepass = assets.Find<Shader>("Shaders/ForwardRendering/Prepass.slang");

    private readonly Handle<Shader> _forward = assets.Find<Shader>("Shaders/ForwardRendering/Forward.slang");

    private readonly Dictionary<(ShaderTypeArgument, BatchPhase, AlphaMode, bool), BatchShaders> _shaders = [];

    private readonly List<SortedItem> _sorted = [];

    private readonly List<uint> _sortedWords = [];

    private readonly IndirectRange[] _ranges = new IndirectRange[2];

    private readonly List<IndirectRange> _impostorRanges = [];

    private readonly Clears _clears = new(assets, gpu);

    public Result<ViewTextures> GetTargets(int view, Size size)
    {
        const TextureUsages Target = TextureUsages.ColorTarget | TextureUsages.Sampled;
        Result<GpuTexture> depth = gpu.GetTransientTexture(
            new TextureDescription(
                "Depth",
                size.Width,
                size.Height,
                GpuFormat.D32Sfloat,
                TextureUsages.DepthTarget | TextureUsages.Sampled | TextureUsages.CopySource
            ),
            view
        );
        Result<GpuTexture> normals = gpu.GetTransientTexture(
            new TextureDescription("Normals", size.Width, size.Height, GpuFormat.A2B10G10R10Unorm, Target),
            view
        );
        Result<GpuTexture> motion = gpu.GetTransientTexture(
            new TextureDescription("Motion", size.Width, size.Height, GpuFormat.R16G16Sfloat, Target),
            view
        );
        Result<GpuTexture> deferredBase = gpu.GetTransientTexture(
            new TextureDescription("Deferred base", size.Width, size.Height, GpuFormat.R8G8B8A8Unorm, Target),
            view
        );
        Result<GpuTexture> deferredProperties = gpu.GetTransientTexture(
            new TextureDescription("Deferred properties", size.Width, size.Height, GpuFormat.R8G8B8A8Unorm, Target),
            view
        );
        Result<GpuTexture> color = gpu.GetTransientTexture(
            new TextureDescription(
                "Color",
                size.Width,
                size.Height,
                GpuFormat.R16G16B16A16Sfloat,
                Target | TextureUsages.Storage | TextureUsages.CopySource
            ),
            view
        );
        Result<GpuTexture> background = gpu.GetTransientTexture(
            new TextureDescription(
                "Transmission background",
                size.Width,
                size.Height,
                GpuFormat.R16G16B16A16Sfloat,
                TextureUsages.Sampled | TextureUsages.CopyDestination
            ),
            view
        );
        // The depth of the opaque picture. The transmissive batches write the view's depth as they draw, so they cannot
        // read it to tell what is in front of them: Bevy keeps the prepass depth apart from the depth of the main pass
        // for the same reason.
        Result<GpuTexture> backgroundDepth = gpu.GetTransientTexture(
            new TextureDescription(
                "Transmission depth",
                size.Width,
                size.Height,
                GpuFormat.D32Sfloat,
                TextureUsages.Sampled | TextureUsages.CopyDestination
            ),
            view
        );
        Result found = Result.FindFailure(
            depth,
            normals,
            motion,
            deferredBase,
            deferredProperties,
            color,
            background,
            backgroundDepth
        );
        if (!found.Ok)
            return Result.Failure(found.Error);

        return Result.Success(
            new ViewTextures(
                depth.Value,
                normals.Value,
                motion.Value,
                deferredBase.Value,
                deferredProperties.Value,
                color.Value,
                background.Value,
                backgroundDepth.Value
            )
        );
    }

    /// <summary>
    /// Uploads the clusters of the view and its <c>Lights</c>: the directional light with the shadow gem's cascades,
    /// the ambient light and the cluster tables.
    /// </summary>
    public Result<GpuBuffer> UploadLights(
        RenderGraph graph,
        in ForwardView view,
        Clusters clusters,
        in GpuScene scene,
        SceneSun? sun,
        ShadowMaps? shadows,
        float ambientLuminance,
        Vector4 ambientFloor,
        AdaptedExposure? exposure
    )
    {
        int clusterCount = Math.Max(clusters.ClusterCount, 1);
        int indexCount = Math.Max(clusters.IndexCount, 1);
        Result<GpuBuffer> offsets = gpu.GetBuffer(
            new BufferDescription(
                "Cluster offsets and counts",
                (long)BitOperations.RoundUpToPowerOf2((ulong)clusterCount * 2 * 16)
            ),
            view.Index
        );
        Result<GpuBuffer> indices = gpu.GetBuffer(
            new BufferDescription("Cluster indices", (long)BitOperations.RoundUpToPowerOf2((ulong)indexCount * 4)),
            view.Index
        );
        Result<GpuBuffer> lights = gpu.GetBuffer(
            new BufferDescription("View lights", Marshal.SizeOf<GpuLights>()),
            view.Index
        );
        Result found = Result.FindFailure(offsets, indices, lights);
        if (!found.Ok)
            return Result.Failure(found.Error);

        Span<UInt4> offsetRows = graph.Upload<UInt4>(offsets.Value, clusterCount * 2);
        Span<uint> indexRows = graph.Upload<uint>(indices.Value, indexCount);
        if (offsetRows.IsEmpty || indexRows.IsEmpty)
            return Result.Failure("the upload ring has no room for the clusters.");

        offsetRows.Clear();
        clusters.Write(offsetRows, indexRows);
        UInt3 dimensions = clusters.Dimensions;
        GpuLights row = new()
        {
            AmbientColor = new Vector4(ambientLuminance, ambientLuminance, ambientLuminance, 1),
            AmbientFloor = ambientFloor,
            AdaptedExposure = exposure?.Exposure.Id ?? 0,
            ClusterDimensionsX = dimensions.X,
            ClusterDimensionsY = dimensions.Y,
            ClusterDimensionsZ = dimensions.Z,
            ClusterCount = (uint)clusters.ClusterCount,
            ClusterFactors = clusters.Factors,
            ClusteredLights = scene.Lights.Id,
            ClusterOffsetsAndCounts = offsets.Value.Id,
            ClusterableObjectIndexLists = indices.Value.Id,
        };
        if (sun is { } light)
        {
            row.DirectionalLight = Lights.ToDirectional(light);
            row.DirectionalLightCount = 1;
            if (shadows is { } maps && light.CastsShadows && !maps.Cascades.IsEmpty)
            {
                ReadOnlySpan<DirectionalCascade> cascades = maps.Cascades.Span;
                int count = Math.Min(cascades.Length, 4);
                for (int i = 0; i < count; i++)
                {
                    row.DirectionalLight.Cascades[i] = new GpuDirectionalCascade
                    {
                        ClipFromWorld = cascades[i].ClipFromWorld,
                        TexelSize = cascades[i].TexelSize,
                        FarBound = cascades[i].FarBound,
                    };
                }

                row.DirectionalLight.NumCascades = (uint)count;
                // Bevy's CascadeShadowConfig default overlap.
                row.DirectionalLight.CascadesOverlapProportion = 0.2f;
                row.DirectionalLight.Flags = 1;
            }
        }

        return graph.Upload(lights.Value, [row])
            ? lights
            : Result.Failure("the upload ring has no room for the lights.");
    }

    /// <summary>
    /// Records Bevy's contact shadows of the view's directional light into a mask, between the prepass and the forward
    /// pass: from each pixel a short ray marches the prepass depth towards the light. None when they are off, there
    /// is no directional light, or the shader is not built yet.
    /// </summary>
    public Result<GpuTexture> DrawContactShadows(
        RenderGraph graph,
        in ForwardView view,
        SceneSun? sun,
        ForwardRenderingSettings settings
    )
    {
        if (sun is not { } light || settings.ContactShadowSteps <= 0 || settings.ContactShadowLength <= 0)
            return Result.Success(GpuTexture.None);

        GpuState state = gpu.GetState(_contactShadows);
        if (state == GpuState.Failed)
            return Result.Failure("the contact shadows' shader was not built.");

        if (state != GpuState.Ready)
            return Result.Success(GpuTexture.None);

        Result<GpuTexture> mask = gpu.GetTransientTexture(
            new TextureDescription("Contact shadows", view.Size.Width, view.Size.Height, GpuFormat.R8Unorm),
            view.Index
        );
        Result<GpuBuffer> constants = gpu.GetBuffer(
            new BufferDescription("Contact shadow constants", Marshal.SizeOf<ContactShadowConstants>()),
            view.Index
        );
        Result<GpuSampler> linear = gpu.GetSampler(
            new SamplerDescription
            {
                Filter = TextureFilter.Linear,
                MipFilter = TextureFilter.Nearest,
                Wrap = TextureWrap.Clamp,
            }
        );
        Result<GpuSampler> nearest = gpu.GetSampler(
            new SamplerDescription
            {
                Filter = TextureFilter.Nearest,
                MipFilter = TextureFilter.Nearest,
                Wrap = TextureWrap.Clamp,
            }
        );
        Result<ViewTextures> targets = GetTargets(view.Index, view.Size);
        Result found = Result.FindFailure(mask, constants, linear, nearest, targets);
        if (!found.Ok)
            return Result.Failure(found.Error);

        ContactShadowConstants row = new()
        {
            View = view.View.Id,
            Depth = targets.Value.Depth.Id,
            DepthLinearSampler = linear.Value.Id,
            DepthNearestSampler = nearest.Value.Id,
            Mask = mask.Value.Id,
            DirectionToLight = light.DirectionToLight,
            LinearSteps = (uint)settings.ContactShadowSteps,
            Thickness = settings.ContactShadowThickness,
            Length = settings.ContactShadowLength,
            FrameCount = view.FrameCount,
        };
        if (!graph.Upload(constants.Value, [row]))
            return Result.Failure("the upload ring has no room for the contact shadows' constants.");

        graph
            .Compute("Contact shadows", _contactShadows, new GpuConstants(constants.Value.Id), ForwardStages.Lighting)
            .Reads(constants.Value, view.View, targets.Value.Depth)
            .Writes(mask.Value)
            .DispatchOver(view.Size.Width, view.Size.Height);

        return Result.Success(mask.Value);
    }

    /// <summary>
    /// Records the passes of the view, and returns its constants.
    /// </summary>
    public Result<GpuBuffer> Draw(
        RenderGraph graph,
        in ForwardView view,
        in GpuScene scene,
        in DrawInputs input,
        ForwardConstants constants,
        GpuBuffer lights,
        Instances instances,
        GpuTexture contactShadows
    )
    {
        Result<ViewTextures> targets = GetTargets(view.Index, view.Size);
        Result<GpuSampler> sampler = gpu.GetSampler(new SamplerDescription { Wrap = TextureWrap.Clamp });
        Result<GpuBuffer> buffer = gpu.GetBuffer(
            new BufferDescription("Forward constants", Marshal.SizeOf<ForwardConstants>()),
            view.Index
        );
        Result found = Result.FindFailure(targets, sampler, buffer);
        if (!found.Ok)
            return Result.Failure(found.Error);

        ViewTextures textures = targets.Value;
        constants.TransmissionBackground = textures.Background.Id;
        constants.TransmissionDepth = textures.BackgroundDepth.Id;
        constants.TransmissionSampler = sampler.Value.Id;
        if (!graph.Upload(buffer.Value, [constants]))
            return Result.Failure("the upload ring has no room for the view's constants.");

        DrawLists draws = input.Draws;
        ReadOnlySpan<SceneBatch> batches = scene.Batches.Span;
        GpuConstants header = new(buffer.Value.Id);
        ReadOnlySpan<GpuResource> reads =
        [
            buffer.Value,
            view.View,
            lights,
            scene.Constants,
            scene.Vertices,
            scene.Instances,
            scene.Meshes,
            scene.Materials,
            scene.Failures,
            scene.Lights,
            view.PointEffects.Rows,
            input.Exposure?.Exposure ?? GpuBuffer.None,
            input.Draws.Slots,
        ];

        // The forward passes also read the contact shadows' mask, which is written after the prepass.
        Span<GpuResource> forwardReads = stackalloc GpuResource[reads.Length + 1];
        reads.CopyTo(forwardReads);
        forwardReads[^1] = contactShadows;

        // The prepass, early then late, of the batches that occlude: the first of each clears its targets.
        bool isCleared = false;
        for (int list = DrawLists.EarlyList; list <= DrawLists.LateList; list++)
        {
            RenderStage stage = list == DrawLists.EarlyList ? ForwardStages.PrepassEarly : ForwardStages.PrepassLate;
            for (int i = 0; i < batches.Length; i++)
            {
                SceneBatch batch = batches[i];
                if (batch.Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
                    continue;

                TargetLoad load = isCleared ? TargetLoad.Keep : TargetLoad.Clear;
                isCleared = true;
                _ranges[0] = draws.GetRange(list, i, batch);
                BatchShaders shaders = GetShaders(batch);
                graph
                    .Draw(
                        shaders.PrepassName,
                        shaders.Prepass,
                        new GpuRenderTargets
                        {
                            Colors =
                            [
                                new GpuTarget { Texture = textures.Normals, Load = load },
                                new GpuTarget { Texture = textures.Motion, Load = load },
                                new GpuTarget { Texture = textures.DeferredBase, Load = load },
                                new GpuTarget { Texture = textures.DeferredProperties, Load = load },
                            ],
                            Depth = new GpuTarget { Texture = textures.Depth, Load = load },
                        },
                        header,
                        stage
                    )
                    .Reads(reads)
                    .Indirect(draws.Arguments, draws.Counts)
                    .DrawIndexedIndirectCount(draws.Indices, draws.Arguments, draws.Counts, _ranges.AsSpan(0, 1));
            }

            if (input.Impostors is { } impostors && SetImpostorRanges(draws, batches, list, list))
            {
                TargetLoad load = isCleared ? TargetLoad.Keep : TargetLoad.Clear;
                isCleared = true;
                graph
                    .Draw(
                        "Prepass impostors",
                        new DrawShaders(impostors.Vertex, impostors.PrepassPixel)
                        {
                            Depth = DepthMode.TestAndWrite,
                            Cull = CullMode.None,
                        },
                        new GpuRenderTargets
                        {
                            Colors =
                            [
                                new GpuTarget { Texture = textures.Normals, Load = load },
                                new GpuTarget { Texture = textures.Motion, Load = load },
                                new GpuTarget { Texture = textures.DeferredBase, Load = load },
                                new GpuTarget { Texture = textures.DeferredProperties, Load = load },
                            ],
                            Depth = new GpuTarget { Texture = textures.Depth, Load = load },
                        },
                        new GpuConstants(buffer.Value.Id, impostors.Table.Id),
                        stage
                    )
                    .Reads(reads)
                    .Reads(impostors.Table)
                    .Reads(impostors.Reads.Span)
                    .Indirect(draws.ImpostorArguments, draws.ImpostorCounts)
                    .DrawIndirectCount(
                        draws.ImpostorArguments,
                        draws.ImpostorCounts,
                        CollectionsMarshal.AsSpan(_impostorRanges)
                    );
            }
        }

        // A view with nothing that occludes still clears its prepass targets, which the passes after it read.
        if (!isCleared)
            ClearPrepass(graph, textures);

        bool isColorCleared = false;
        for (int i = 0; i < batches.Length; i++)
        {
            SceneBatch batch = batches[i];
            if (batch.Phase is not (BatchPhase.Opaque or BatchPhase.Masked))
                continue;

            // The batches that draw in the prepass have draws in both lists.
            _ranges[0] = draws.GetRange(DrawLists.EarlyList, i, batch);
            _ranges[1] = draws.GetRange(DrawLists.LateList, i, batch);
            TargetLoad load = isColorCleared ? TargetLoad.Keep : TargetLoad.Clear;
            isColorCleared = true;
            DrawForward(
                graph,
                batch,
                textures,
                header,
                ForwardStages.Opaque,
                load,
                forwardReads,
                input,
                new IndirectDraws(draws.Indices, draws.Arguments, draws.Counts, 2)
            );
        }

        if (input.Impostors is { } drawn && SetImpostorRanges(draws, batches, DrawLists.EarlyList, DrawLists.LateList))
        {
            TargetLoad load = isColorCleared ? TargetLoad.Keep : TargetLoad.Clear;
            isColorCleared = true;
            graph
                .Draw(
                    "Forward impostors",
                    new DrawShaders(drawn.Vertex, drawn.ForwardPixel)
                    {
                        Depth = DepthMode.TestAndWrite,
                        Cull = CullMode.None,
                    },
                    new GpuRenderTargets
                    {
                        Colors = [new GpuTarget { Texture = textures.Color, Load = load }],
                        Depth = new GpuTarget { Texture = textures.Depth },
                    },
                    new GpuConstants(buffer.Value.Id, drawn.Table.Id),
                    ForwardStages.Opaque
                )
                .Reads(forwardReads)
                .Reads(drawn.Table)
                .Reads(drawn.Reads.Span)
                .Reads(ReadsOf(input.Shadows?.Reads))
                .Reads(ReadsOf(input.Occlusion?.Reads))
                .Reads(ReadsOf(input.SkyLight?.Reads))
                .Reads(ReadsOf(input.SkyOcclusion?.Reads))
                .Reads(ReadsOf(input.Reflections?.Reads))
                .Indirect(draws.ImpostorArguments, draws.ImpostorCounts)
                .DrawIndirectCount(
                    draws.ImpostorArguments,
                    draws.ImpostorCounts,
                    CollectionsMarshal.AsSpan(_impostorRanges)
                );
        }

        // A view with nothing opaque still starts from black, which the sky draws over.
        if (!isColorCleared)
            ClearColor(graph, textures.Color);

        // The sorted draws draw the mesh itself, from the scene's indices: a level of detail gem's indices have their own
        // places.
        Result sorted = DrawSorted(graph, view, scene, instances, textures, header, forwardReads, input, scene.Indices);
        if (!sorted.Ok)
            return Result.Failure(sorted.Error);

        return buffer;
    }

    /// <summary>
    /// What a gem's record says the shading reads, or nothing without the gem.
    /// </summary>
    private static ReadOnlySpan<GpuResource> ReadsOf(ReadOnlyMemory<GpuResource>? reads) =>
        reads is { } held ? held.Span : [];

    /// <summary>
    /// Bevy's blend of each alpha mode (<c>MeshPipeline::specialize</c> in <c>crates/bevy_pbr/src/render/mesh.rs</c>):
    /// Blend, Premultiplied and Add share the premultiplied blend, as the shader's <c>premultiply_alpha</c> takes it.
    /// </summary>
    private static BlendMode BlendModeOf(AlphaMode alphaMode) =>
        alphaMode switch
        {
            AlphaMode.Blend or AlphaMode.Premultiplied or AlphaMode.Add => BlendMode.Alpha,
            AlphaMode.Multiply => BlendMode.Multiply,
            AlphaMode.Opaque or AlphaMode.Mask => BlendMode.Opaque,
            _ => BlendMode.Opaque,
        };

    /// <summary>
    /// Orders the sorted items as Bevy's sorted phases do: the transmissive ones first, then the transparent ones, each
    /// from the farthest to the nearest.
    /// </summary>
    private static int CompareSorted(SortedItem a, SortedItem b) =>
        a.Phase != b.Phase ? a.Phase.CompareTo(b.Phase) : b.Distance.CompareTo(a.Distance);

    /// <summary>
    /// Puts the impostor draw of each opaque and masked batch, in lists <paramref name="first"/> to
    /// <paramref name="last"/>, into <c>_impostorRanges</c>. Returns false when there is none.
    /// </summary>
    private bool SetImpostorRanges(in DrawLists draws, ReadOnlySpan<SceneBatch> batches, int first, int last)
    {
        _impostorRanges.Clear();
        for (int list = first; list <= last; list++)
        {
            for (int i = 0; i < batches.Length; i++)
            {
                if (batches[i].Phase is BatchPhase.Opaque or BatchPhase.Masked)
                    _impostorRanges.Add(draws.GetImpostorRange(list, i));
            }
        }

        return _impostorRanges.Count > 0;
    }

    /// <summary>
    /// Records one forward pass of a batch into the view's colour, which draws the first ranges of <c>_ranges</c>.
    /// </summary>
    private void DrawForward(
        RenderGraph graph,
        in SceneBatch batch,
        in ViewTextures textures,
        GpuConstants header,
        RenderStage stage,
        TargetLoad load,
        ReadOnlySpan<GpuResource> reads,
        in DrawInputs input,
        IndirectDraws draws
    ) =>
        graph
            .Draw(
                GetShaders(batch).ForwardName,
                GetShaders(batch).Forward,
                new GpuRenderTargets
                {
                    Colors = [new GpuTarget { Texture = textures.Color, Load = load }],
                    Depth = new GpuTarget { Texture = textures.Depth },
                },
                header,
                stage
            )
            .Reads(reads)
            .Reads(batch.Phase == BatchPhase.Transmissive ? [textures.Background, textures.BackgroundDepth] : [])
            .Reads(ReadsOf(input.Shadows?.Reads))
            .Reads(ReadsOf(input.Occlusion?.Reads))
            .Reads(ReadsOf(input.SkyLight?.Reads))
            .Reads(ReadsOf(input.SkyOcclusion?.Reads))
            .Reads(ReadsOf(input.Reflections?.Reads))
            .Indirect(draws.Arguments, draws.Counts)
            .DrawIndexedIndirectCount(draws.Indices, draws.Arguments, draws.Counts, _ranges.AsSpan(0, draws.Ranges));

    /// <summary>
    /// Bevy's Transmissive3d and Transparent3d phases: each instance of the transmissive and transparent batches on its
    /// own, sorted by its distance from the view, the farthest first. A run of instances of one batch draws in one
    /// pass. Before the first transmissive one, the opaque picture is copied for it to refract.
    /// </summary>
    /// <remarks>
    /// The draws are written on the CPU, as Bevy sorts them, so they are not culled and draw the full mesh, not a
    /// level of detail.
    /// </remarks>
    private Result DrawSorted(
        RenderGraph graph,
        in ForwardView view,
        in GpuScene scene,
        Instances instances,
        in ViewTextures textures,
        GpuConstants header,
        ReadOnlySpan<GpuResource> reads,
        in DrawInputs input,
        GpuBuffer indices
    )
    {
        ReadOnlySpan<int> rows = CollectionsMarshal.AsSpan(instances.SortedRows);
        if (rows.IsEmpty)
            return Result.Success();

        ReadOnlySpan<GpuInstance> instanceRows = CollectionsMarshal.AsSpan(instances.Rows);
        ReadOnlySpan<SceneBatch> batches = scene.Batches.Span;
        ReadOnlySpan<SceneMesh> meshes = scene.MeshList.Span;
        Matrix4x4 viewFromWorld = view.Matrices.ViewFromWorld;
        _sorted.Clear();
        foreach (int row in rows)
        {
            GpuInstance instance = instanceRows[row];
            // Bevy's ViewRangefinder3d::distance_translation: the view depth of the instance's origin.
            float distance = Vector3.Transform(instance.WorldFromLocal.W, viewFromWorld).Z;
            _sorted.Add(new SortedItem(batches[(int)instance.Batch].Phase, distance, row, (int)instance.Batch));
        }

        _sorted.Sort(_compareSorted);

        // The arguments of each draw, then a count for each run.
        int runs = 0;
        _sortedWords.Clear();
        for (int i = 0; i < _sorted.Count; i++)
        {
            SortedItem item = _sorted[i];
            SceneMesh mesh = meshes[(int)instanceRows[item.Row].Mesh];
            _sortedWords.Add((uint)mesh.IndexCount);
            _sortedWords.Add(1);
            _sortedWords.Add((uint)mesh.FirstIndex);
            _sortedWords.Add(unchecked((uint)mesh.VertexOffset));
            // The instance itself, which the vertex stage reads with DIRECT_INSTANCE_BIT, not a slot of the culling.
            _sortedWords.Add((uint)item.Row | DirectInstanceBit);
            if (i == 0 || _sorted[i - 1].Batch != item.Batch)
                runs++;
        }

        int countsStart = _sortedWords.Count;
        int length = 0;
        for (int i = 0; i < _sorted.Count; i++)
        {
            length++;
            if (i + 1 == _sorted.Count || _sorted[i + 1].Batch != _sorted[i].Batch)
            {
                _sortedWords.Add((uint)length);
                length = 0;
            }
        }

        Result<GpuBuffer> sortedDraws = gpu.GetBuffer(
            new BufferDescription(
                "Sorted draws",
                (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(_sortedWords.Count * sizeof(uint), 256)),
                BufferUsages.Storage | BufferUsages.Indirect
            ),
            view.Index
        );
        if (!sortedDraws.Ok)
            return Result.Failure(sortedDraws.Error);

        GpuBuffer arguments = sortedDraws.Value;
        if (!graph.Upload(arguments, CollectionsMarshal.AsSpan(_sortedWords)))
            return Result.Failure("the upload ring has no room for the sorted draws.");

        bool isCopied = false;
        int first = 0;
        int run = 0;
        while (first < _sorted.Count)
        {
            int last = first;
            while (last + 1 < _sorted.Count && _sorted[last + 1].Batch == _sorted[first].Batch)
            {
                last++;
            }

            SceneBatch batch = batches[_sorted[first].Batch];
            RenderStage stage =
                batch.Phase == BatchPhase.Transmissive ? ForwardStages.Transmissive : ForwardStages.Transparent;
            if (batch.Phase == BatchPhase.Transmissive && !isCopied)
            {
                graph.Copy(textures.Color, textures.Background, stage);
                graph.Copy(textures.Depth, textures.BackgroundDepth, stage);
                isCopied = true;
            }

            _ranges[0] = new IndirectRange(
                (ulong)first * DrawLists.ArgumentBytes,
                (ulong)(countsStart + run) * sizeof(uint),
                (uint)(last - first + 1)
            );
            DrawForward(
                graph,
                batch,
                textures,
                header,
                stage,
                TargetLoad.Keep,
                reads,
                input,
                new IndirectDraws(indices, arguments, arguments, 1)
            );
            first = last + 1;
            run++;
        }

        return Result.Success();
    }

    private void ClearPrepass(RenderGraph graph, in ViewTextures textures) =>
        _clears.Clear(
            graph,
            new GpuRenderTargets
            {
                Colors =
                [
                    new GpuTarget { Texture = textures.Normals, Load = TargetLoad.Clear },
                    new GpuTarget { Texture = textures.Motion, Load = TargetLoad.Clear },
                    new GpuTarget { Texture = textures.DeferredBase, Load = TargetLoad.Clear },
                    new GpuTarget { Texture = textures.DeferredProperties, Load = TargetLoad.Clear },
                ],
                Depth = new GpuTarget { Texture = textures.Depth, Load = TargetLoad.Clear },
            },
            ForwardStages.PrepassEarly
        );

    private void ClearColor(RenderGraph graph, GpuTexture color) =>
        _clears.Clear(
            graph,
            new GpuRenderTargets { Colors = [new GpuTarget { Texture = color, Load = TargetLoad.Clear }] },
            ForwardStages.Opaque
        );

    /// <summary>
    /// The prepass and forward shaders of a batch, Bevy's pipelines for its phase and its sides, and the names of its
    /// passes, which name its material so that the GPU time of each batch shows on its own.
    /// </summary>
    private BatchShaders GetShaders(in SceneBatch batch)
    {
        (ShaderTypeArgument, BatchPhase, AlphaMode, bool) key = (
            batch.Material,
            batch.Phase,
            batch.AlphaMode,
            batch.IsDoubleSided
        );
        if (_shaders.TryGetValue(key, out BatchShaders shaders))
            return shaders;

        CullMode cull = batch.IsDoubleSided ? CullMode.None : CullMode.Back;
        ShaderEntry prepassPixel = new()
        {
            Module = _prepass,
            Name = batch.Phase == BatchPhase.Masked ? "DrawMaskedPrepassPixel" : "DrawPrepassPixel",
            Stage = ShaderStage.Pixel,
            TypeArguments = [batch.Material],
        };
        ShaderEntry forwardPixel = new()
        {
            Module = _forward,
            Name = batch.Phase == BatchPhase.Masked ? "DrawMaskedForwardPixel" : "DrawForwardPixel",
            Stage = ShaderStage.Pixel,
            TypeArguments = [batch.Material],
        };
        string phase = batch.Phase switch
        {
            BatchPhase.Masked => " masked",
            BatchPhase.Opaque => string.Empty,
            BatchPhase.Transmissive or BatchPhase.Transparent => " sorted",
            _ => throw new ArgumentOutOfRangeException(nameof(batch), batch.Phase, "A batch has no such phase."),
        };
        string material = $" {batch.Material.Type}{(batch.IsDoubleSided ? " two-sided" : string.Empty)}";
        shaders = new BatchShaders(
            new DrawShaders(_meshVertex, prepassPixel) { Depth = DepthMode.TestAndWrite, Cull = cull },
            new DrawShaders(_meshVertex, forwardPixel)
            {
                // A surface that blends tests against the depth of the opaque ones and writes none, as Bevy's.
                Depth = BlendModeOf(batch.AlphaMode) == BlendMode.Opaque ? DepthMode.TestAndWrite : DepthMode.Test,
                Blend = BlendModeOf(batch.AlphaMode),
                Cull = cull,
            },
            "Prepass" + phase + material,
            "Forward" + phase + material
        );
        _shaders[key] = shaders;

        return shaders;
    }
}

/// <summary>
/// An instance that draws on its own in a sorted phase: its phase, its view depth, its row and its batch.
/// </summary>
internal readonly record struct SortedItem(BatchPhase Phase, float Distance, int Row, int Batch);

/// <summary>
/// The indirect draws of a forward pass: the index buffer, the arguments and counts, and how many ranges it draws.
/// </summary>
internal readonly record struct IndirectDraws(GpuBuffer Indices, GpuBuffer Arguments, GpuBuffer Counts, int Ranges);

/// <summary>
/// The prepass and forward shaders of a batch, and the names of its passes.
/// </summary>
internal readonly record struct BatchShaders(
    DrawShaders Prepass,
    DrawShaders Forward,
    string PrepassName,
    string ForwardName
);
