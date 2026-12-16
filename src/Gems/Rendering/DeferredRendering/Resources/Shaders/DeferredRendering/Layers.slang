// The transparency's layers of a view: the list of surface rows that each pixel keeps, and its two nearest rows, which
// a renderer's resolve keeps as the pixel's layers. A gem that writes the images of SurfaceImages writes each layer of
// a pixel with WriteSurfaceLayers, or reads the surface of each layer with LoadLayerPoint. A renderer that resolves
// the layers fills TransparencyConstants (GBuffer.Layers in GBuffer.cs holds them).
module "DeferredRendering/Layers";
import Core.Heap;
import Core.Pass;
import View.View;
import World.World;

// The layers that the resolve keeps at each pixel.
public static const uint LAYER_COUNT = 2u;

// The pixels across a tile of the resolve.
public static const uint TILE_SIZE = 8u;

// The bytes of a row in the pool: seven words of the surface and the next row.
public static const uint ROW_BYTES = 32u;

// The twin of TransparencyConstants in Constants.cs.
public struct TransparencyConstants
{
    public uint width;
    public uint height;
    // The rows that the pool holds.
    public uint row_capacity;
    // The tiles across the view.
    public uint tiles_x;
    // The first row of each pixel's list, as its index + 1, 0 for none.
    public BufferRef heads;
    public BufferRef rows;
    // Words: 0 the rows taken, 1 the fragments dropped as the pool was full, 2 the most rows at one pixel.
    public BufferRef counters;
    // The pixels in each tile that a fragment touched.
    public BufferRef tile_counts;
    // Four rows of arguments, then two lists of tile indices. The rows: the resolve's dispatch (tiles, 1, 1, 0), the
    // draw of the near layer (vertices, tiles, 0, 0), the draw of the far layer (vertices, far tiles, 0, 0) and the
    // copy of the far tiles (far tiles, 1, 1, 0). The first list holds each tile that a fragment touched, after the
    // rows; the second, after a list's room, each tile with a pixel of two layers.
    public BufferRef tiles;
    // The rows of each pixel's layers, nearest first, as index + 1, 0 for none. Only the pixels of a touched tile
    // hold their layers.
    public BufferRef layers;
}

// The bits of the row's flags byte that hold the mesh flags.
public static const uint ROW_POROUS_BIT = 1u << 5u;

// The mesh flags of a row's flags byte.
public uint DecodeRowMeshFlags(uint flags)
{
    uint mesh_flags = 0u;
    if ((flags & ROW_POROUS_BIT) != 0u)
        mesh_flags |= MESH_FLAGS_POROUS_BIT;
    return mesh_flags;
}

// A unit normal from its octahedral encoding in two 12-bit parts (Cigolle et al. 2014, "A Survey of Efficient
// Representations for Independent Unit Vectors").
public float3 UnpackNormal(uint p)
{
    float2 e = float2(p & 4095u, (p >> 12u) & 4095u) / 4095.0 * 2.0 - 1.0;
    float3 n = float3(e, 1.0 - abs(e.x) - abs(e.y));
    float t = saturate(-n.z);
    n.xy += select(n.xy >= 0.0, -t, t);
    return normalize(n);
}

// The tile of the resolve that holds a pixel.
public uint GetLayerTile(TransparencyConstants list, uint2 pixel)
{
    return (pixel.y / TILE_SIZE) * list.tiles_x + pixel.x / TILE_SIZE;
}

// Whether a fragment touched the tile of a pixel. Only the pixels of a touched tile hold their layers.
public bool IsLayerTileTouched(TransparencyConstants list, uint2 pixel)
{
    return list.tile_counts.Load<uint>(GetLayerTile(list, pixel) * 4u) != 0u;
}

// The rows of a pixel's layers, nearest first, as index + 1, 0 for none. Read them only at a touched tile.
public uint2 LoadLayerHeads(TransparencyConstants list, uint2 pixel)
{
    return list.layers.Load<uint2>((pixel.y * list.width + pixel.x) * 8u);
}

// The surface of the layer at a pixel, 0 for the nearest: its depth, its normal and its mesh flags, or false when the
// pixel has no such layer. list_id is the layers' constants (GBuffer.Layers in GBuffer.cs of DeferredRendering), 0
// for none.
public bool LoadLayerPoint(uint list_id, uint2 pixel, uint layer, out float depth, out float3 N, out uint mesh_flags)
{
    depth = 0.0;
    N = float3(0.0, 1.0, 0.0);
    mesh_flags = 0u;
    uint4 first;
    if (!LoadLayerFirstWords(list_id, pixel, layer, first))
        return false;

    depth = asfloat(first.x);
    N = UnpackNormal(first.z);
    mesh_flags = DecodeRowMeshFlags(first.w >> 24u);
    return true;
}

// The perceptual roughness of the layer at a pixel, 0 for the nearest, or false when the pixel has no such layer.
public bool LoadLayerRoughness(uint list_id, uint2 pixel, uint layer, out float perceptual_roughness)
{
    perceptual_roughness = 1.0;
    uint4 first;
    if (!LoadLayerFirstWords(list_id, pixel, layer, first))
        return false;

    // The roughness is the low byte of the last word, as PackUnorm4 writes it.
    perceptual_roughness = float(first.w & 255u) / 255.0;
    return true;
}

// The first words of the row of the layer at a pixel: the depth, the base colour, the normal in the low 24 bits, then
// the roughness, the metallic and the reflectance with the flags in the top byte. False when the pixel has no such
// layer.
bool LoadLayerFirstWords(uint list_id, uint2 pixel, uint layer, out uint4 first)
{
    first = uint4(0u);
    if (list_id == 0u)
        return false;

    TransparencyConstants list = LoadConstants<TransparencyConstants>(list_id);
    if (!IsLayerTileTouched(list, pixel))
        return false;

    uint2 layers = LoadLayerHeads(list, pixel);
    uint head = layer == 0u ? layers.x : layers.y;
    if (head == 0u)
        return false;

    first = list.rows.Load<uint4>((head - 1u) * ROW_BYTES);
    return true;
}

// What a pass that writes images of SurfaceImages gives to WriteSurfaceLayers: the write of each layer of a pixel.
public interface ISurfaceWriter
{
    // Writes layer 0 of a pixel whose opaque surface has the prepass depth `depth`.
    void StoreOpaque(GpuView view, uint2 pixel, float depth);

    // Writes layer 0 of a pixel that has no opaque surface.
    void StoreNone(uint2 pixel);

    // Writes layer `layer`, from 1, of a pixel: a layer of the transparency, with its depth, its normal and its mesh
    // flags.
    void StoreLayer(GpuView view, uint2 pixel, uint layer, float depth, float3 N, uint mesh_flags);
}

// Writes each layer of a pixel of the images of SurfaceImages: layer 0 for the opaque surface of the pixel, or for no
// surface, and the layers after it for the transparency's layers. depth is the depth of the prepass, and list_id the
// layers' constants, 0 for none. A pixel outside the view, which a dispatch in groups of threads reaches, writes
// nothing.
public void WriteSurfaceLayers<TWriter : ISurfaceWriter>(
    TWriter writer,
    GpuView view,
    TextureRef depth,
    uint list_id,
    uint2 pixel)
{
    if (any(float2(pixel) >= view.viewport.zw))
        return;

    float opaque_depth = depth.Load(int2(pixel), 0).r;
    if (opaque_depth > 0.0)
        writer.StoreOpaque(view, pixel, opaque_depth);
    else
        writer.StoreNone(pixel);

    for (uint layer = 0u; layer < LAYER_COUNT; layer++)
    {
        float layer_depth;
        float3 N;
        uint mesh_flags;
        if (!LoadLayerPoint(list_id, pixel, layer, layer_depth, N, mesh_flags))
            continue;

        writer.StoreLayer(view, pixel, layer + 1u, layer_depth, N, mesh_flags);
    }
}
