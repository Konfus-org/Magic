using System.Collections.Immutable;

namespace Magic.Media;

/// <summary>
/// A piece of the world that opens as one: its chunks, evenly sized and placed by where they are, and other prefabs.
/// </summary>
/// <remarks>
/// A gem reads its files.
/// </remarks>
public sealed class Domain : IAsset<Domain>
{
    /// <summary>
    /// Metres each chunk of the domain covers on each axis: a chunk's positions are relative to its corner.
    /// </summary>
    public float ChunkSize { get; set; } = 128;

    public ImmutableArray<Chunk> Chunks { get; init; } = [];

    /// <summary>
    /// The prefabs that are no chunk, at the domain's origin.
    /// </summary>
    public ImmutableArray<AssetHandle<Prefab>> Globals { get; init; } = [];

    public void AddHandles(ISet<ulong> ids)
    {
        foreach (Chunk chunk in Chunks)
        {
            chunk.Prefab.AddTo(ids);
        }

        foreach (AssetHandle<Prefab> global in Globals)
        {
            global.AddTo(ids);
        }
    }
}

/// <summary>
/// One chunk of a <see cref="Domain"/>: which, counted in chunks along each axis, and what it holds.
/// </summary>
public readonly record struct Chunk(int X, int Y, int Z, AssetHandle<Prefab> Prefab);
