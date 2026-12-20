using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Media;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The instances on the GPU: a row for each mesh of each renderer whose model and material are ready, and the
/// batches that draw them.
/// </summary>
/// <remarks>
/// It keeps every renderer that the game thread sent. A renderer that only moved rewrites its own rows, and the frame
/// after rewrites them again so its previous transform catches up. When the renderers or what draws them change, all
/// the rows are made again. A renderer whose model changes draws the model that it drew before until the new one is
/// ready, so a swap of models shows no hole. Render thread.
/// </remarks>
internal sealed class Instances(Assets assets, GpuMeshes meshes, GpuMaterials materials, GpuFailures failures)
{
    // Read one time: a default that is missing logs an error on each read.
    private readonly AssetHandle<Material> _defaultMaterial = assets.GetDefault<Material>();

    private readonly AssetHandle<Model> _defaultModel = assets.GetDefault<Model>();

    private readonly Dictionary<Entity, Tracked> _tracked = [];

    private readonly List<Entity> _moved = [];

    private readonly List<Entity> _movedBefore = [];

    private readonly List<(int First, int Count)> _dirty = [];

    private readonly Dictionary<DrawBatch, int> _batchIndices = [];

    /// <summary>
    /// The meshes of one renderer that draw, with their materials, while its rows are made.
    /// </summary>
    private readonly List<(int Mesh, GpuMaterial Material)> _draws = [];

    /// <summary>
    /// The draw group of each batch and mesh, as <see cref="GetGroup"/> numbers them.
    /// </summary>
    private readonly Dictionary<(int Batch, uint Mesh), int> _groupIds = [];

    private readonly List<int> _groupBatches = [];

    private readonly List<uint> _groupMeshes = [];

    private readonly List<uint> _groupPlaces = [];

    /// <summary>
    /// The mesh of each draw group, by its place.
    /// </summary>
    private readonly List<uint> _placedMeshes = [];

    /// <summary>
    /// The first draw of each draw group, by its place.
    /// </summary>
    private readonly List<uint> _firstDraws = [];

    /// <summary>
    /// The versions of the models and the materials when the rows were last made.
    /// </summary>
    private (int Models, int Materials) _madeAt = (-1, -1);

    private bool _isAllDirty = true;

    /// <summary>
    /// Whether the rows were made again and are not yet all on the GPU.
    /// </summary>
    private bool _isUnsent;

    // The models and the materials that the rows use. Each frame asks for them, so that they stay on the GPU.
    private readonly HashSet<AssetHandle<Model>> _usedModels = [];

    private readonly HashSet<MaterialInstance> _usedMaterials = [];

    public List<GpuInstance> Rows { get; } = [];

    public List<DrawBatch> Batches { get; } = [];

    /// <summary>
    /// The mesh and the level of detail of each draw. The instances of one batch and one mesh are a draw group, which
    /// draws at a draw for each level of detail of the mesh (<see cref="WorldMesh.LevelCount"/>), from its first draw
    /// on. A batch's groups are in a row.
    /// </summary>
    public List<GpuDraw> Draws { get; } = [];

    public List<GpuBatch> BatchRows { get; } = [];

    /// <summary>
    /// How each mesh is drawn, by the index of the mesh, as <see cref="GpuWorld.MeshUses"/> says.
    /// </summary>
    public List<MeshUse> MeshUses { get; } = [];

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
            if (!exists || tracked.Item.Renderer != item.Renderer)
            {
                // It keeps the model that it drew, to draw while its new model loads.
                AssetHandle<Model> drawn = exists ? tracked.Drawn : AssetHandle<Model>.None;
                tracked = new Tracked(item, item.WorldFromLocal, 0, 0) { Drawn = drawn };
                _isAllDirty = true;

                continue;
            }

            // Only the transform changed: its own rows are written again, if it has any.
            if (tracked.Item.WorldFromLocal == item.WorldFromLocal)
                continue;

            // The previous transform is the one that the last frame drew. A renderer that moved again since then, as
            // when one render frame takes more than one game frame, keeps it.
            if (!tracked.IsMoved)
                tracked.Previous = tracked.Item.WorldFromLocal;

            tracked.Item = item;
            if (tracked.RowCount == 0 || tracked.IsMoved)
                continue;

            tracked.IsMoved = true;
            _moved.Add(item.Entity);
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
        foreach (AssetHandle<Model> used in _usedModels)
        {
            meshes.Get(used);
        }

        foreach (MaterialInstance used in _usedMaterials)
        {
            materials.TryGet(used, out _);
        }

        (int, int) versions = (meshes.Version, materials.Version);
        if (!_isAllDirty && versions == _madeAt)
            return;

        // What moved stays in its lists, so that the rows made again keep its motion and its catch-up of the next frame.
        Make();
        _madeAt = versions;
        _isAllDirty = false;
        _isUnsent = true;
        _dirty.Clear();
    }

    /// <summary>
    /// Uploads the rows: all of them, with the batches and the draws, after <see cref="Prepare"/> made them again, else
    /// those of what moved.
    /// </summary>
    /// <returns>False when the upload ring has no room; the rows are sent again next frame.</returns>
    public bool Update(Resources gpu, GpuBuffer rows, GpuBuffer batchRows, GpuBuffer draws)
    {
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
        if (_isUnsent)
        {
            _dirty.Clear();
            _isUnsent = !(
                gpu.Upload(rows, CollectionsMarshal.AsSpan(Rows))
                && gpu.Upload(batchRows, CollectionsMarshal.AsSpan(BatchRows))
                && gpu.Upload(draws, CollectionsMarshal.AsSpan(Draws))
            );

            return !_isUnsent;
        }

        int rowBytes = Unsafe.SizeOf<GpuInstance>();
        foreach ((int first, int count) in _dirty)
        {
            ReadOnlySpan<GpuInstance> written = CollectionsMarshal.AsSpan(Rows).Slice(first, count);
            if (!gpu.Upload(rows, written, (ulong)first * (ulong)rowBytes))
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
        Draws.Clear();
        _groupIds.Clear();
        _batchIndices.Clear();
        _usedModels.Clear();
        _usedMaterials.Clear();
        foreach (Entity entity in _tracked.Keys)
        {
            ref Tracked tracked = ref CollectionsMarshal.GetValueRefOrNullRef(_tracked, entity);
            // A renderer that drew last frame keeps the transform that it drew there as its previous one. One that did
            // not draw has no motion.
            if (tracked.RowCount == 0)
                tracked.Previous = tracked.Item.WorldFromLocal;

            tracked.FirstRow = Rows.Count;
            tracked.RowCount = 0;
            Renderer renderer = tracked.Item.Renderer;
            if (renderer.Model == AssetHandle<Model>.None)
                continue;

            GpuResource<GpuModel> model = meshes.Get(renderer.Model);
            _usedModels.Add(renderer.Model);
            AssetHandle<Model> drawn = renderer.Model;
            bool isFailed = model.State == GpuState.Failed;
            string? modelError = meshes.GetError(renderer.Model);
            if (isFailed)
            {
                model = meshes.Get(_defaultModel);
                _usedModels.Add(_defaultModel);
            }
            else if (model.State != GpuState.Ready && tracked.Drawn != AssetHandle<Model>.None)
            {
                // While its new model loads, a renderer draws the model that it drew before, so a swap shows no hole.
                GpuResource<GpuModel> before = meshes.Get(tracked.Drawn);
                if (before.State == GpuState.Ready)
                {
                    model = before;
                    drawn = tracked.Drawn;
                    _usedModels.Add(drawn);
                }
            }

            if (model.State != GpuState.Ready)
                continue;

            if (!isFailed)
                tracked.Drawn = drawn;

            // A model that did not load is a cube of one metre, with its path.
            GpuMaterial failed = default;
            bool hasFailed = isFailed && materials.TryGetFailure(FailureKind.Model, out failed);
            if (hasFailed)
            {
                string path =
                    assets.GetPath(renderer.Model) ?? renderer.Model.Id.ToString(CultureInfo.InvariantCulture);
                failed = failed with
                {
                    Failure = failures.Get(FailureKind.Model, path, modelError ?? "it did not load."),
                };
            }

            MaterialSet set = renderer.Materials;
            _draws.Clear();
            for (int mesh = 0; mesh < model.Value.MaterialSlots.Length; mesh++)
            {
                if (isFailed)
                {
                    if (hasFailed)
                        _draws.Add((mesh, failed));

                    continue;
                }

                MaterialInstance instance =
                    set.Count == 0
                        ? new MaterialInstance { Handle = _defaultMaterial }
                        : set[model.Value.MaterialSlots[mesh]];

                // A mesh whose slot is empty, when the renderer has materials, does not draw.
                if (instance.Handle == AssetHandle<Material>.None)
                    continue;

                _usedMaterials.Add(instance);
                if (materials.TryGet(instance, out GpuMaterial material))
                    _draws.Add((mesh, material));
            }

            // A renderer with a porous material, such as a tree with its leaves, is porous whole: its bark too, so that
            // light goes through the trunk and the branches as through the leaves.
            InstanceBits porous = _draws.Exists(static d => (d.Material.Flags & InstanceBits.Porous) != 0)
                ? InstanceBits.Porous
                : InstanceBits.None;
            foreach ((int mesh, GpuMaterial material) in _draws)
            {
                bool castsShadows = !renderer.IsShadowless && material.CastsShadows;
                InstanceBits flags = material.Flags | porous;
                if (castsShadows)
                    flags |= InstanceBits.ShadowCaster;

                int batch = GetBatch(material, castsShadows);
                Rows.Add(
                    new GpuInstance
                    {
                        Flags = (uint)flags,
                        Mesh = (uint)(model.Value.FirstMesh + mesh),
                        Material = material.Row,
                        Batch = (uint)batch,
                        Failure = material.Failure,
                        FirstDraw = GetGroup(batch, (uint)(model.Value.FirstMesh + mesh)),
                    }
                );
                tracked.RowCount++;
            }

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
            DrawBatch batch = Batches[i];
            Batches[i] = batch with { FirstDraw = first };
            BatchRows.Add(
                new GpuBatch
                {
                    FirstDraw = (uint)first,
                    MaxDraws = (uint)batch.MaxDraws,
                    Phase = (uint)batch.Phase,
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
        uint determinantFlag = world.GetDeterminant() > 0 ? (uint)InstanceBits.SignDeterminantModel3x3 : 0;
        Span<GpuInstance> rows = CollectionsMarshal.AsSpan(Rows).Slice(tracked.FirstRow, tracked.RowCount);
        foreach (ref GpuInstance row in rows)
        {
            row.WorldFromLocal = GpuAffine.From(world);
            row.PreviousWorldFromLocal = GpuAffine.From(tracked.Previous);
            // The inverse transpose of the 3x3: the rows of the transpose are the inverse's columns.
            row.LocalFromWorldTransposeX = new Vector3(inverse.M11, inverse.M21, inverse.M31);
            row.LocalFromWorldTransposeY = new Vector3(inverse.M12, inverse.M22, inverse.M32);
            row.LocalFromWorldTransposeZ = new Vector3(inverse.M13, inverse.M23, inverse.M33);
            row.Flags = (row.Flags & ~(uint)InstanceBits.SignDeterminantModel3x3) | determinantFlag;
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
            (Vector3 center, Vector3 halfExtents) = meshes.GetBounds(row.Mesh);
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
    /// <see cref="PlaceGroups"/> puts each batch's groups in a row. A row holds it as its first draw until then.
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
    /// Numbers the draw groups again so that each batch's are in a row, and gives each group a draw for each level of
    /// detail of its mesh, after the draws of the groups before it. Each batch's draws are those of its groups, and
    /// each row gets the first draw of its group.
    /// </summary>
    private void PlaceGroups()
    {
        Span<int> counts = Batches.Count <= 256 ? stackalloc int[Batches.Count] : new int[Batches.Count];
        Span<int> drawCounts = Batches.Count <= 256 ? stackalloc int[Batches.Count] : new int[Batches.Count];
        counts.Clear();
        drawCounts.Clear();
        for (int group = 0; group < _groupBatches.Count; group++)
        {
            counts[_groupBatches[group]]++;
            drawCounts[_groupBatches[group]] += meshes.GetLevelCount(_groupMeshes[group]);
        }

        // Each batch's first group, then each group's place.
        Span<int> next = Batches.Count <= 256 ? stackalloc int[Batches.Count] : new int[Batches.Count];
        int first = 0;
        for (int i = 0; i < Batches.Count; i++)
        {
            next[i] = first;
            Batches[i] = Batches[i] with { MaxDraws = drawCounts[i] };
            first += counts[i];
        }

        CollectionsMarshal.SetCount(_groupPlaces, _groupBatches.Count);
        CollectionsMarshal.SetCount(_placedMeshes, _groupBatches.Count);
        for (int group = 0; group < _groupBatches.Count; group++)
        {
            int place = next[_groupBatches[group]]++;
            _groupPlaces[group] = (uint)place;
            _placedMeshes[place] = _groupMeshes[group];
        }

        // The draws of each place, in the order of the places, so that each batch's draws are in a row from its first
        // draw, in the order of its groups and then their levels.
        CollectionsMarshal.SetCount(_firstDraws, _groupBatches.Count);
        for (int place = 0; place < _placedMeshes.Count; place++)
        {
            uint mesh = _placedMeshes[place];
            _firstDraws[place] = (uint)Draws.Count;
            int levels = meshes.GetLevelCount(mesh);
            for (int level = 0; level < levels; level++)
            {
                Draws.Add(new GpuDraw { Mesh = mesh, Level = (uint)level });
            }
        }

        foreach (ref GpuInstance row in CollectionsMarshal.AsSpan(Rows))
        {
            row.FirstDraw = _firstDraws[(int)_groupPlaces[(int)row.FirstDraw]];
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

            MeshUse use = MeshUses[mesh];
            MeshUses[mesh] =
                use.InstanceCount == 0
                    ? new MeshUse(1, i, (int)rows[i].Batch, (InstanceBits)rows[i].Flags)
                    : use with
                    {
                        InstanceCount = use.InstanceCount + 1,
                    };
        }
    }

    /// <summary>
    /// The batch of a material: one for each material shader, phase, alpha mode, sides, and whether it casts shadows.
    /// Porous and solid instances share a batch: a view that keeps only the solid surfaces drops the porous ones by
    /// their instance flag.
    /// </summary>
    private int GetBatch(in GpuMaterial material, bool castsShadows)
    {
        // The key is the batch before it has draws.
        DrawBatch key = new(
            material.Type,
            material.Phase,
            material.AlphaMode,
            material.IsDoubleSided,
            castsShadows,
            0,
            0
        );
        if (_batchIndices.TryGetValue(key, out int index))
            return index;

        index = Batches.Count;
        _batchIndices[key] = index;
        Batches.Add(key);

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

        /// <summary>
        /// The model that the renderer last drew when it was ready: what it draws while a new model loads.
        /// </summary>
        public AssetHandle<Model> Drawn { get; set; }
    }
}
