using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Graphics;
using Magic.Media;

namespace Magic.ForwardRendering;

/// <summary>
/// The instances on the GPU: a row for each mesh of each renderer whose model and material are ready, and the
/// batches that draw them.
/// </summary>
/// <remarks>
/// It keeps every renderer that the game thread sent. A renderer that only moved rewrites its own rows, and the frame
/// after rewrites them again so its previous transform catches up. When the renderers or what draws them change, all
/// the rows are made again. Render thread.
/// </remarks>
internal sealed class Instances(Assets assets, Models models, Materials materials, Failures failures)
{
    // Read one time: a default that is missing logs an error on each read.
    private readonly Handle<Material> _defaultMaterial = assets.GetDefault<Material>();

    private readonly Handle<Model> _defaultModel = assets.GetDefault<Model>();

    private readonly Dictionary<Entity, Tracked> _tracked = [];

    private readonly List<Entity> _moved = [];

    private readonly List<Entity> _movedBefore = [];

    private readonly List<(int First, int Count)> _dirty = [];

    private readonly Dictionary<BatchKey, int> _batchIndices = [];

    /// <summary>
    /// The meshes of one renderer that draw, with their materials, while its rows are made.
    /// </summary>
    private readonly List<(int Mesh, MaterialDraw Draw)> _draws = [];

    /// <summary>
    /// The draw group of each batch and mesh, as <see cref="GetGroup"/> numbers them.
    /// </summary>
    private readonly Dictionary<(int Batch, uint Mesh), int> _groupIds = [];

    private readonly List<int> _groupBatches = [];

    private readonly List<uint> _groupMeshes = [];

    private readonly List<uint> _groupPlaces = [];

    /// <summary>
    /// The versions of the models and the materials when the rows were last made.
    /// </summary>
    private (int Models, int Materials) _madeAt = (-1, -1);

    private bool _isAllDirty = true;

    /// <summary>
    /// Whether the rows were made again and are not yet all on the GPU.
    /// </summary>
    private bool _isUnsent;

    public List<GpuInstance> Rows { get; } = [];

    public List<SceneBatch> Batches { get; } = [];

    /// <summary>
    /// The mesh of each draw group: the instances of one batch and one mesh, which draw together, each group's
    /// instances at <see cref="MeshLods.MaxLevels"/> draws, one for each level of detail. A batch's groups are in a
    /// row.
    /// </summary>
    public List<uint> GroupMeshes { get; } = [];

    public List<GpuBatch> BatchRows { get; } = [];

    /// <summary>
    /// The rows of the instances that draw one at a time, back to front: those of the transmissive and transparent
    /// batches.
    /// </summary>
    public List<int> SortedRows { get; } = [];

    /// <summary>
    /// How each mesh is drawn, by the index of the mesh, as <see cref="GpuScene.MeshUses"/> says.
    /// </summary>
    public List<SceneMeshUse> MeshUses { get; } = [];

    /// <summary>
    /// Counts the times that <see cref="Rows"/> were made again.
    /// </summary>
    public uint Version { get; private set; }

    /// <summary>
    /// Counts the frames in which an instance moved.
    /// </summary>
    public uint MovedVersion { get; private set; }

    /// <summary>
    /// The least corner of the world box around the instances that moved in the frame that <see cref="MovedVersion"/>
    /// last counted, where they were and where they are.
    /// </summary>
    public Vector3 MovedMin { get; private set; }

    /// <summary>
    /// The greatest corner of that box.
    /// </summary>
    public Vector3 MovedMax { get; private set; }

    /// <summary>
    /// Takes in the renderers that came, changed or went.
    /// </summary>
    public void Apply(RendererChanges changes)
    {
        foreach (RendererItem item in changes.Changed)
        {
            ref Tracked tracked = ref CollectionsMarshal.GetValueRefOrAddDefault(
                _tracked,
                item.Entity,
                out bool exists
            );
            if (exists && tracked.Item.Renderer == item.Renderer)
            {
                // Only the transform changed: its own rows are written again, if it has any.
                if (tracked.Item.WorldFromLocal != item.WorldFromLocal)
                {
                    tracked.Previous = tracked.Item.WorldFromLocal;
                    tracked.Item = item;
                    if (tracked.RowCount > 0 && !tracked.IsMoved)
                    {
                        tracked.IsMoved = true;
                        _moved.Add(item.Entity);
                    }
                }

                continue;
            }

            tracked = new Tracked(item, item.WorldFromLocal, 0, 0);
            _isAllDirty = true;
        }

        foreach (Entity entity in changes.Removed)
        {
            _isAllDirty |= _tracked.Remove(entity);
        }
    }

    /// <summary>
    /// Makes the rows again when the renderers or their models and materials changed, so that <see cref="Rows"/>
    /// holds this frame's count before its buffer is asked for.
    /// </summary>
    public void Prepare()
    {
        (int, int) versions = (models.Version, materials.Version);
        if (!_isAllDirty && versions == _madeAt)
            return;

        Make();
        _madeAt = versions;
        _isAllDirty = false;
        _isUnsent = true;
        _moved.Clear();
        _movedBefore.Clear();
        _dirty.Clear();
    }

    /// <summary>
    /// Uploads the rows: all of them after <see cref="Prepare"/> made them again, else those of what moved.
    /// </summary>
    /// <returns>False when the upload ring has no room; the rows are sent again next frame.</returns>
    public bool Update(RenderGraph graph, GpuBuffer rows, GpuBuffer batchRows)
    {
        if (_isUnsent)
        {
            _isUnsent = !(
                graph.Upload(rows, CollectionsMarshal.AsSpan(Rows))
                && graph.Upload(batchRows, CollectionsMarshal.AsSpan(BatchRows))
            );

            return !_isUnsent;
        }

        // What moved last frame and not since gets its previous transform caught up.
        foreach (Entity entity in _movedBefore)
        {
            ref Tracked tracked = ref CollectionsMarshal.GetValueRefOrNullRef(_tracked, entity);
            // What moved again keeps the transform of the last frame, and its rows are written one time, below.
            if (!Unsafe.IsNullRef(ref tracked) && !tracked.IsMoved)
            {
                tracked.Previous = tracked.Item.WorldFromLocal;
                Write(tracked);
            }
        }

        if (_moved.Count > 0)
        {
            MovedVersion++;
            MovedMin = new Vector3(float.PositiveInfinity);
            MovedMax = new Vector3(float.NegativeInfinity);
        }

        foreach (Entity entity in _moved)
        {
            ref Tracked tracked = ref CollectionsMarshal.GetValueRefOrNullRef(_tracked, entity);
            if (Unsafe.IsNullRef(ref tracked))
                continue;

            tracked.IsMoved = false;
            Write(tracked);
            AddMovedBounds(tracked);
        }

        _movedBefore.Clear();
        _movedBefore.AddRange(_moved);
        _moved.Clear();
        int rowBytes = Marshal.SizeOf<GpuInstance>();
        foreach ((int first, int count) in _dirty)
        {
            ReadOnlySpan<GpuInstance> written = CollectionsMarshal.AsSpan(Rows).Slice(first, count);
            if (!graph.Upload(rows, written, (ulong)first * (ulong)rowBytes))
            {
                _isAllDirty = true;
                _dirty.Clear();

                return false;
            }
        }

        _dirty.Clear();

        return true;
    }

    /// <summary>
    /// Makes a row for each mesh of each renderer whose model and material are on the GPU, and the batches that draw
    /// them, each batch's draws after the batches before it.
    /// </summary>
    private void Make()
    {
        Rows.Clear();
        Batches.Clear();
        BatchRows.Clear();
        SortedRows.Clear();
        GroupMeshes.Clear();
        _groupIds.Clear();
        _batchIndices.Clear();
        foreach (Entity entity in _tracked.Keys)
        {
            ref Tracked tracked = ref CollectionsMarshal.GetValueRefOrNullRef(_tracked, entity);
            tracked.FirstRow = Rows.Count;
            tracked.RowCount = 0;
            tracked.IsMoved = false;
            Ecs.Components.Renderer renderer = tracked.Item.Renderer;
            if (renderer.Model == Handle<Model>.None)
                continue;

            ModelEntry model = models.Get(renderer.Model);
            bool isFailed = model.State == GpuState.Failed;
            string? modelError = model.Error;
            if (isFailed)
                model = models.Get(_defaultModel);

            if (model.State != GpuState.Ready)
                continue;

            MaterialSet set = renderer.Materials;
            _draws.Clear();
            for (int mesh = 0; mesh < model.MaterialSlots.Length; mesh++)
            {
                MaterialDraw draw;
                if (isFailed)
                {
                    if (!materials.TryGetFailure(FailureKind.Model, out draw))
                        continue;

                    // A model that did not load is a cube of one metre, with its path.
                    string path =
                        assets.GetPath(renderer.Model) ?? renderer.Model.Id.ToString(CultureInfo.InvariantCulture);
                    draw = draw with
                    {
                        Failure = failures.Get(FailureKind.Model, path, modelError ?? "it did not load."),
                    };
                }
                else
                {
                    MaterialInstance instance =
                        set.Count == 0
                            ? new MaterialInstance { Handle = _defaultMaterial }
                            : set[model.MaterialSlots[mesh]];

                    // A mesh whose slot is empty, when the renderer has materials, does not draw.
                    if (instance.Handle == Handle<Material>.None || !materials.TryGet(instance, out draw))
                        continue;
                }

                _draws.Add((mesh, draw));
            }

            // A renderer with a porous material, such as a tree with its leaves, is porous to the sky whole: its bark
            // too, so that the sky's occlusion fades through the trunk and the branches as through the leaves.
            InstanceFlags porous = _draws.Exists(static d => (d.Draw.Flags & InstanceFlags.PorousToSky) != 0)
                ? InstanceFlags.PorousToSky
                : InstanceFlags.None;
            foreach ((int mesh, MaterialDraw draw) in _draws)
            {
                bool castsShadows = !renderer.IsShadowless && draw.CastsShadows;
                InstanceFlags flags = draw.Flags | porous | InstanceFlags.ShadowReceiver;
                if (castsShadows)
                    flags |= InstanceFlags.ShadowCaster;

                int batch = GetBatch(draw, castsShadows);
                if (draw.Phase is BatchPhase.Transmissive or BatchPhase.Transparent)
                    SortedRows.Add(Rows.Count);

                Rows.Add(
                    new GpuInstance
                    {
                        Flags = (uint)flags,
                        Mesh = (uint)(model.FirstMesh + mesh),
                        Material = draw.Row,
                        Batch = (uint)batch,
                        Failure = draw.Failure,
                        Group = GetGroup(batch, (uint)(model.FirstMesh + mesh)),
                    }
                );
                tracked.RowCount++;
            }

            tracked.Previous = tracked.Item.WorldFromLocal;
            Write(tracked);
        }

        _dirty.Clear();
        PlaceGroups();
        CountMeshUses();
        Version++;

        // The instances of each batch, so that each batch's slots in a list follow those of the batches before it.
        int[] batchInstances = new int[Batches.Count];
        foreach (GpuInstance row in Rows)
        {
            batchInstances[row.Batch]++;
        }

        int first = 0;
        int firstSlot = 0;
        for (int i = 0; i < Batches.Count; i++)
        {
            SceneBatch batch = Batches[i];
            Batches[i] = batch with { FirstDraw = first };
            BatchFlags flags = batch.Phase is BatchPhase.Opaque or BatchPhase.Masked
                ? BatchFlags.Prepass | BatchFlags.Reflective
                : BatchFlags.None;

            BatchRows.Add(
                new GpuBatch
                {
                    FirstDraw = (uint)first,
                    MaxDraws = (uint)batch.MaxDraws,
                    Flags = (uint)flags,
                    FirstSlot = (uint)firstSlot,
                }
            );
            first += batch.MaxDraws;
            firstSlot += batchInstances[i];
        }
    }

    /// <summary>
    /// Writes the transforms of the rows of <paramref name="tracked"/>, and marks them to be uploaded.
    /// </summary>
    private void Write(in Tracked tracked)
    {
        if (tracked.RowCount == 0)
            return;

        Matrix4x4 world = tracked.Item.WorldFromLocal;
        Matrix4x4.Invert(world, out Matrix4x4 inverse);
        uint determinantFlag = world.GetDeterminant() > 0 ? (uint)InstanceFlags.SignDeterminantModel3x3 : 0;
        Span<GpuInstance> rows = CollectionsMarshal.AsSpan(Rows).Slice(tracked.FirstRow, tracked.RowCount);
        foreach (ref GpuInstance row in rows)
        {
            row.WorldFromLocal = GpuAffine.From(world);
            row.PreviousWorldFromLocal = GpuAffine.From(tracked.Previous);
            // The inverse transpose of the 3x3: the rows of the transpose are the inverse's columns.
            row.LocalFromWorldTransposeX = new Vector3(inverse.M11, inverse.M21, inverse.M31);
            row.LocalFromWorldTransposeY = new Vector3(inverse.M12, inverse.M22, inverse.M32);
            row.LocalFromWorldTransposeZ = new Vector3(inverse.M13, inverse.M23, inverse.M33);
            row.Flags = (row.Flags & ~(uint)InstanceFlags.SignDeterminantModel3x3) | determinantFlag;
        }

        _dirty.Add((tracked.FirstRow, tracked.RowCount));
    }

    /// <summary>
    /// Grows the box of what moved by the meshes of an instance, at its last place and at its place now.
    /// </summary>
    private void AddMovedBounds(in Tracked tracked)
    {
        ReadOnlySpan<GpuInstance> rows = CollectionsMarshal.AsSpan(Rows).Slice(tracked.FirstRow, tracked.RowCount);
        foreach (ref readonly GpuInstance row in rows)
        {
            (Vector3 center, Vector3 halfExtents) = models.GetBounds(row.Mesh);
            AddMovedBox(center, halfExtents, tracked.Previous);
            AddMovedBox(center, halfExtents, tracked.Item.WorldFromLocal);
        }
    }

    /// <summary>
    /// Grows the box of what moved by a box of a mesh under a transform: the box around the turned box.
    /// </summary>
    private void AddMovedBox(Vector3 center, Vector3 halfExtents, in Matrix4x4 world)
    {
        Vector3 worldCenter = Vector3.Transform(center, world);
        Vector3 reach =
            (Vector3.Abs(new Vector3(world.M11, world.M12, world.M13)) * halfExtents.X)
            + (Vector3.Abs(new Vector3(world.M21, world.M22, world.M23)) * halfExtents.Y)
            + (Vector3.Abs(new Vector3(world.M31, world.M32, world.M33)) * halfExtents.Z);
        MovedMin = Vector3.Min(MovedMin, worldCenter - reach);
        MovedMax = Vector3.Max(MovedMax, worldCenter + reach);
    }

    /// <summary>
    /// The draw group of <paramref name="mesh"/> in <paramref name="batch"/>, numbered as they come until
    /// <see cref="PlaceGroups"/> puts each batch's groups in a row.
    /// </summary>
    private uint GetGroup(int batch, uint mesh)
    {
        ref int group = ref CollectionsMarshal.GetValueRefOrAddDefault(_groupIds, (batch, mesh), out bool exists);
        if (!exists)
        {
            group = _groupBatches.Count;
            _groupBatches.Add(batch);
            _groupMeshes.Add(mesh);
        }

        return (uint)group;
    }

    /// <summary>
    /// Numbers the draw groups again so that each batch's are in a row, and gives each batch its draws: its groups'
    /// draws, <see cref="MeshLods.MaxLevels"/> each.
    /// </summary>
    private void PlaceGroups()
    {
        Span<int> counts = Batches.Count <= 256 ? stackalloc int[Batches.Count] : new int[Batches.Count];
        counts.Clear();
        foreach (int batch in _groupBatches)
        {
            counts[batch]++;
        }

        // Each batch's first group, then each group's place.
        Span<int> next = Batches.Count <= 256 ? stackalloc int[Batches.Count] : new int[Batches.Count];
        int first = 0;
        for (int i = 0; i < Batches.Count; i++)
        {
            next[i] = first;
            Batches[i] = Batches[i] with { MaxDraws = counts[i] * MeshLods.MaxLevels };
            first += counts[i];
        }

        CollectionsMarshal.SetCount(_groupPlaces, _groupBatches.Count);
        CollectionsMarshal.SetCount(GroupMeshes, _groupBatches.Count);
        for (int group = 0; group < _groupBatches.Count; group++)
        {
            int place = next[_groupBatches[group]]++;
            _groupPlaces[group] = (uint)place;
            GroupMeshes[place] = _groupMeshes[group];
        }

        foreach (ref GpuInstance row in CollectionsMarshal.AsSpan(Rows))
        {
            row.Group = _groupPlaces[(int)row.Group];
        }

        _groupBatches.Clear();
        _groupMeshes.Clear();
    }

    /// <summary>
    /// Counts the instances of each mesh into <see cref="MeshUses"/>, with the first of them and its batch.
    /// </summary>
    private void CountMeshUses()
    {
        MeshUses.Clear();
        ReadOnlySpan<GpuInstance> rows = CollectionsMarshal.AsSpan(Rows);
        for (int i = 0; i < rows.Length; i++)
        {
            int mesh = (int)rows[i].Mesh;
            while (MeshUses.Count <= mesh)
            {
                MeshUses.Add(default);
            }

            SceneMeshUse use = MeshUses[mesh];
            MeshUses[mesh] =
                use.InstanceCount == 0
                    ? new SceneMeshUse(1, i, (int)rows[i].Batch)
                    : use with
                    {
                        InstanceCount = use.InstanceCount + 1,
                    };
        }
    }

    private int GetBatch(in MaterialDraw draw, bool castsShadows)
    {
        BatchKey key = new(draw.Type, draw.Phase, draw.AlphaMode, draw.IsDoubleSided, castsShadows);
        if (_batchIndices.TryGetValue(key, out int index))
            return index;

        index = Batches.Count;
        _batchIndices[key] = index;
        Batches.Add(new SceneBatch(draw.Type, draw.Phase, draw.AlphaMode, draw.IsDoubleSided, castsShadows, 0, 0));

        return index;
    }

    /// <summary>
    /// A renderer that the game thread sent: what it is, its last transform, and its rows.
    /// </summary>
    private record struct Tracked(RendererItem Item, Matrix4x4 Previous, int FirstRow, int RowCount)
    {
        /// <summary>
        /// Whether the renderer is in the list of what moved since the last frame.
        /// </summary>
        public bool IsMoved { get; set; }
    }

    /// <summary>
    /// What a batch is: its material shader, its phase, its alpha mode, its sides, and whether it casts shadows.
    /// Porous and solid instances share a batch: the sky occlusion's map of the solid surfaces drops the porous ones
    /// by their instance flag.
    /// </summary>
    private readonly record struct BatchKey(
        ShaderTypeArgument Type,
        BatchPhase Phase,
        AlphaMode AlphaMode,
        bool IsDoubleSided,
        bool CastsShadows
    );
}
