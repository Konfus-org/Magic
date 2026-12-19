using System.Buffers;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.LevelsOfDetail;

/// <summary>
/// Makes the coarse models of each model whose <c>.meta</c> has the tag <see cref="CoarseModels.Tag"/>: for each mesh,
/// its coarsest level of detail whose error is no more than the metres that the name gives, with only the vertices
/// that the level uses.
/// </summary>
/// <remarks>
/// The levels are the ones that <see cref="LevelsPreprocessor"/> makes, so a coarse model draws as the model does at a
/// distance where the culling picks that level, and its meshes keep the borders that the model's meshes share. A level
/// made by pruning grows parts with vertices of its own, so a coarse model does not use one.
/// </remarks>
internal sealed class CoarseGenerator(LevelsPreprocessor preprocessor) : IAssetGenerator<Model, Model>
{
    public string Tag => CoarseModels.Tag;

    /// <summary>
    /// Raised when the bytes written change shape, or the coarse models are made in a different way. It holds the
    /// preprocessor's version, so new levels make new coarse models.
    /// </summary>
    public int Version => 1 + (preprocessor.Version * 100);

    public Result<Model> Generate(Model source, string name)
    {
        if (!CoarseModels.TryGetError(name, out float error))
            return Result.Failure($"\"{name}\" names no coarse model: a name is an error in metres above 0.");

        ModelLevels levels = preprocessor.Preprocess(source);
        Mesh[] meshes = new Mesh[source.Meshes.Length];
        for (int mesh = 0; mesh < meshes.Length; mesh++)
        {
            Mesh full = source.Meshes[mesh];

            // The coarsest level of the chain whose error fits, or level 0, the mesh itself.
            ReadOnlySpan<uint> indices = full.Indices.Span;
            foreach (LevelRange level in levels.Levels)
            {
                if (level.Mesh != mesh || level.Error > error)
                    continue;

                ReadOnlySpan<uint> picked = levels.Indices.AsSpan(level.FirstIndex, level.IndexCount);
                // A level that uses vertices beyond the mesh's own, as a pruned one does, is not used.
                if (picked.Length > 0 && picked.IndexOfAnyExceptInRange(0u, (uint)full.Vertices.Length - 1) < 0)
                    indices = picked;
            }

            meshes[mesh] = Compact(full, indices);
        }

        return Result.Success(new Model { Meshes = [.. meshes], Origin = source.Origin });
    }

    public void Write(Model value, IBufferWriter<byte> bytes) => value.Write(bytes);

    public Result<Model> Read(ReadOnlySpan<byte> bytes) => Model.Read(bytes);

    /// <summary>
    /// The mesh of <paramref name="indices"/> into <paramref name="full"/>'s vertices, with only the vertices that they
    /// use, in the order of <paramref name="full"/>.
    /// </summary>
    private static Mesh Compact(Mesh full, ReadOnlySpan<uint> indices)
    {
        int[] remap = new int[full.Vertices.Length];
        foreach (uint index in indices)
        {
            remap[index] = 1;
        }

        List<Vertex> vertices = [];
        ReadOnlySpan<Vertex> source = full.Vertices.Span;
        for (int vertex = 0; vertex < remap.Length; vertex++)
        {
            if (remap[vertex] == 0)
                continue;

            remap[vertex] = vertices.Count;
            vertices.Add(source[vertex]);
        }

        uint[] compact = new uint[indices.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            compact[i] = (uint)remap[indices[i]];
        }

        return new Mesh
        {
            Vertices = vertices.ToArray(),
            Indices = compact,
            MaterialSlot = full.MaterialSlot,
        };
    }
}
