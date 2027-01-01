using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Gpu;

namespace Magic.Media;

/// <summary>
/// The one vertex layout of every <see cref="Mesh"/>, so all geometry can share one vertex buffer and input layout.
/// </summary>
/// <remarks>
/// Each vertex is <see cref="Size"/> bytes, as the GPU reads them.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public record struct Vertex
{
    /// <summary>
    /// Bytes per vertex: what the shaders and the vertex buffer layout assume.
    /// </summary>
    public const int Size = 52;

    public Vector3 Position;

    public Vector3 Normal;

    /// <summary>
    /// The tangent in xyz, and in w the sign that turns <c>cross(Normal, Tangent.xyz)</c> into the bitangent, 1 or -1.
    /// </summary>
    public Vector4 Tangent;

    public Vector2 Uv;

    /// <summary>
    /// The part of the sky that the rest of its mesh hides from the vertex, from 0 to 1: 0 sees all of it.
    /// </summary>
    /// <remarks>
    /// An importer leaves it 0, and Core bakes it on the GPU for a porous mesh.
    /// </remarks>
    public float Occlusion;
}

/// <summary>
/// One part of a <see cref="Model"/>: triangles drawn with one material.
/// </summary>
public sealed class Mesh
{
    public required ReadOnlyMemory<Vertex> Vertices { get; init; }

    /// <summary>
    /// Three per triangle, into <see cref="Vertices"/>.
    /// </summary>
    public required ReadOnlyMemory<uint> Indices { get; init; }

    /// <summary>
    /// Which of the material slots of whatever draws it it is drawn with, 0 to 7.
    /// </summary>
    public int MaterialSlot { get; init; }

    /// <summary>
    /// The step along an axis of the grid that the renderer packs the positions of a mesh on, for a mesh that reaches
    /// <paramref name="halfExtent"/> metres from the middle of its box and whose farthest coordinate is
    /// <paramref name="reach"/> metres from its origin.
    /// </summary>
    /// <remarks>
    /// The step is a power of two, and a mesh with a smaller half extent and a smaller reach never has a coarser step.
    /// So a vertex on the grid of this step is drawn at the same place by each such mesh that holds it.
    /// </remarks>
    public static float GetPositionStep(float halfExtent, float reach) => PositionPacking.GetStep(halfExtent, reach);
}

/// <summary>
/// The meshes imported from one file, in the engine's frame, with <see cref="Origin"/> moved to (0, 0, 0).
/// </summary>
/// <remarks>
/// The engine's frame is +X right, +Y up, +Z forward, one metre a unit, and triangles clockwise from outside.
/// </remarks>
public sealed class Model : IAsset<Model>
{
    /// <inheritdoc/>
    public static Type ImportSettings => typeof(ModelImport);

    public required ImmutableArray<Mesh> Meshes { get; init; }

    /// <summary>
    /// The point of the model, in the engine's frame and metres, moved to (0, 0, 0): what sits at its entity's
    /// position, and what scale and rotation turn about.
    /// </summary>
    public Vector3 Origin { get; set; }
}

/// <summary>
/// The import settings of a <see cref="Model"/>, which its <c>.meta</c> sets.
/// </summary>
public sealed record ModelImport
{
    /// <summary>
    /// The point of the model, in the engine's frame and metres, that is moved to (0, 0, 0)
    /// (<see cref="Model.Origin"/>).
    /// </summary>
    public Vector3 Origin { get; init; }
}
