// The transparency's layers of a view: the list of surface rows that each pixel keeps, and its two nearest rows, which
// a renderer's resolve keeps as the pixel's layers. A gem that writes a layer of an image of SurfaceImages reads the
// surface of each layer with LoadLayerPoint. A renderer that resolves the layers fills TransparencyConstants
// (TransparencyLayers in RenderRecords.cs holds them).
module "Shading/Layers";
import Core.Heap;
import Core.Pass;
import Scene.Scene;

// The layers that the resolve keeps at each pixel.
public static const uint LAYER_COUNT = 2u;

// The pixels across a tile of the resolve.
public static const uint TILE_SIZE = 8u;

// The bytes of a row in the pool: seven words of the surface and the next row.
public static const uint ROW_BYTES = 32u;

// The twin of TransparencyConstants in ShadingRows.cs.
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
// pixel has no such layer. list_id is the layers' constants (TransparencyLayers in RenderRecords.cs of Core), 0 for
// none.
public bool LoadLayerPoint(uint list_id, uint2 pixel, uint layer, out float depth, out float3 N, out uint mesh_flags)
{
    depth = 0.0;
    N = float3(0.0, 1.0, 0.0);
    mesh_flags = 0u;
    if (list_id == 0u)
        return false;

    TransparencyConstants list = LoadConstants<TransparencyConstants>(list_id);
    if (!IsLayerTileTouched(list, pixel))
        return false;

    uint2 layers = LoadLayerHeads(list, pixel);
    uint head = layer == 0u ? layers.x : layers.y;
    if (head == 0u)
        return false;

    // The first words of the row: the depth, the normal in the low 24 bits, and the flags in the top byte of the last.
    uint4 first = list.rows.Load<uint4>((head - 1u) * ROW_BYTES);
    depth = asfloat(first.x);
    N = UnpackNormal(first.z);
    mesh_flags = DecodeRowMeshFlags(first.w >> 24u);
    return true;
}
