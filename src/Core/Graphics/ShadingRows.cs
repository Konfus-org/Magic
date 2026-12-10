using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Magic.Graphics;

// The rows that one rendering gem writes and another reads, as the shader modules of Core define them.

/// <summary>
/// The twin of <c>GpuCullView</c> in <c>Scene/Lights.slang</c>: a view that a gem writes on the GPU in the frame,
/// which the culling reads (<see cref="CasterViews.GpuViews"/>).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuCullView
{
    public Matrix4x4 ClipFromWorld;
    public FrustumPlanes Planes;
    public float TexelSize;
    public float Extra;
    public float MinRadius;
    public float Pad;
}

/// <summary>
/// The twin of <c>GpuMeshLods</c> in <c>Scene/MeshLods.slang</c>: the levels of detail of one mesh, as
/// <see cref="MeshLods"/> describes them.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuMeshLods
{
    public uint LevelCount;

    public uint Pad0;

    public uint Pad1;

    public uint Pad2;

    public GpuMeshLodLevels Levels;
}

/// <summary>
/// The <see cref="GpuScene.MaxLevels"/> levels of a <see cref="GpuMeshLods"/>, the first <c>LevelCount</c> of them
/// used.
/// </summary>
[InlineArray(GpuScene.MaxLevels)]
public struct GpuMeshLodLevels : IEquatable<GpuMeshLodLevels>
{
    private GpuMeshLod _first;

    public static bool operator ==(GpuMeshLodLevels left, GpuMeshLodLevels right) => left.Equals(right);

    public static bool operator !=(GpuMeshLodLevels left, GpuMeshLodLevels right) => !left.Equals(right);

    public readonly bool Equals(GpuMeshLodLevels other) => ((ReadOnlySpan<GpuMeshLod>)this).SequenceEqual(other);

    public override readonly bool Equals(object? obj) => obj is GpuMeshLodLevels other && Equals(other);

    public override readonly int GetHashCode()
    {
        HashCode hash = default;
        foreach (GpuMeshLod item in (ReadOnlySpan<GpuMeshLod>)this)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// One level of a <see cref="GpuMeshLods"/>: its range of <see cref="MeshLods.Indices"/>, and its error in the mesh's
/// metres.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct GpuMeshLod
{
    public uint FirstIndex;

    public uint IndexCount;

    public float Error;

    public uint Pad;
}

/// <summary>
/// The twin of <c>EnvironmentLightConstants</c> in <c>Shading/EnvironmentLight.slang</c>: the environment's
/// light that the shading reads (<see cref="EnvironmentLight.Constants"/>).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct EnvironmentLightConstants
{
    public uint DiffuseEnvironmentMap;
    public uint EnvironmentMapSampler;
    public uint DiffuseFaceSize;
    public uint SpecularFaceSize;
    public uint SmallestSpecularMipLevelForView;
    public float IntensityForView;
    public SpecularLevels SpecularEnvironmentMaps;
}

/// <summary>
/// The heap ids of the textures of the specular map's levels: <c>ENVIRONMENT_MAP_MAX_LEVELS</c> of
/// <c>Shading/EnvironmentLight.slang</c>.
/// </summary>
[InlineArray(13)]
public struct SpecularLevels : IEquatable<SpecularLevels>
{
    private uint _first;

    public static bool operator ==(SpecularLevels left, SpecularLevels right) => left.Equals(right);

    public static bool operator !=(SpecularLevels left, SpecularLevels right) => !left.Equals(right);

    public readonly bool Equals(SpecularLevels other) => ((ReadOnlySpan<uint>)this).SequenceEqual(other);

    public override readonly bool Equals(object? obj) => obj is SpecularLevels other && Equals(other);

    public override readonly int GetHashCode()
    {
        HashCode hash = default;
        foreach (uint item in (ReadOnlySpan<uint>)this)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// The twin of <c>TransparencyConstants</c> in <c>Shading/Layers.slang</c>: the transparency list of a view and its
/// layers, which a renderer fills and <see cref="TransparencyLayers.Constants"/> holds.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct TransparencyConstants
{
    public uint Width;
    public uint Height;
    public uint RowCapacity;
    public uint TilesX;
    public uint Heads;
    public uint Rows;
    public uint Counters;
    public uint TileCounts;
    public uint Tiles;
    public uint Layers;
}
