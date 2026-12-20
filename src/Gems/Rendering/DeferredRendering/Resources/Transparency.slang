// The transparency list of a view, as Bevy's order-independent transparency keeps one
// (crates/bevy_core_pipeline/src/oit, v0.20.1, MIT or Apache-2.0): each fragment of a transmissive or transparent
// surface in front of the opaque depth appends its surface row to a list for its pixel, in a pool that all pixels
// share. A resolve then keeps the two nearest rows of each pixel as its layers.
//
// Changes from the source:
// - A list holds surface rows, not colours, so that the light pass lights each layer.
// - The rows are in one pool with a list for each pixel, not a fixed count of layers for each pixel.
// - The resolve runs only on the tiles of 8 x 8 pixels that a fragment touched, from a list that the fragments append.
// - The resolve keeps the nearest layers, and does not blend them.
// - Each layer is lit and composed in a pass of its own, the far one first, over a copy of the picture behind it, which
//   it refracts with Bevy's transmission (DeferredRendering/Transmission.slang).
module "DeferredRendering/Transparency";
import Magic.Core.Heap;
import Magic.Core.Math;
import Magic.Core.Pass;
import Magic.Material.IMaterial;
import Magic.Surface.MaterialSurface;
import Magic.View.View;
import Magic.World.World;
import Magic.Shading.Mesh;
import DeferredRendering.Shading;
import Magic.World.Failures;
import DeferredRendering.DepthNormal;
import DeferredRendering.Lights;
import DeferredRendering.Layers;
import DeferredRendering.Lighting;

// The bytes of the tiles' buffer before its first list: four rows of arguments.
static const uint TILES_START = 64u;

// The byte where the list of the tiles with a pixel of two layers starts.
uint GetFarTilesStart(TransparencyConstants list)
{
    return TILES_START + list.tiles_x * ((list.height + TILE_SIZE - 1u) / TILE_SIZE) * 4u;
}

// The tile's place across and down, in tiles.
uint2 GetTileCoordinates(TransparencyConstants list, uint tile)
{
    return uint2(tile % list.tiles_x, tile / list.tiles_x);
}

// The bit of the row's flags byte for the attenuation, beside the mesh flags' bits of DeferredRendering/Layers.slang.
static const uint ROW_ATTENUATION_BIT = 1u << 3u;

// The most index of refraction that a row holds; 1 is the least. It is the range of the row's 8 bits for the index, a
// step of 0.008, and not a value of the source: Bevy keeps the material's index as a float. It holds the index of each
// common transparent solid, such as glass at 1.5 and diamond at 2.42.
static const float MAX_IOR = 3.0;

uint PackUnorm4(float4 v)
{
    uint4 u = uint4(round(saturate(v) * 255.0));
    return u.x | (u.y << 8u) | (u.z << 16u) | (u.w << 24u);
}

float4 UnpackUnorm4(uint p)
{
    return float4(p & 255u, (p >> 8u) & 255u, (p >> 16u) & 255u, p >> 24u) / 255.0;
}

// A colour in the shared-exponent RGB9E5 form of Vulkan's E5B9G9R9_UFLOAT_PACK32, with 32-bit bit math.
uint PackRgb9e5(float3 rgb)
{
    float3 c = clamp(rgb, 0.0, 65408.0);
    float largest = max(c.r, max(c.g, c.b));
    int exponent = max(-16, int(floor(log2(max(largest, 1e-30))))) + 16;
    float scale = exp2(float(exponent - 24));
    if (uint(round(largest / scale)) == 512u)
    {
        exponent++;
        scale *= 2.0;
    }

    uint3 m = min(uint3(round(c / scale)), uint3(511u));
    return m.r | (m.g << 9u) | (m.b << 18u) | (uint(exponent) << 27u);
}

float3 UnpackRgb9e5(uint p)
{
    float scale = exp2(float(int(p >> 27u) - 24));
    return float3(p & 511u, (p >> 9u) & 511u, (p >> 18u) & 511u) * scale;
}

// The octahedral encoding of a unit normal in two 12-bit parts, as UnpackNormal of DeferredRendering/Layers.slang reads
// it.
uint PackNormal(float3 n)
{
    n /= abs(n.x) + abs(n.y) + abs(n.z);
    float2 e = n.z >= 0.0 ? n.xy : (1.0 - abs(n.yx)) * select(n.xy >= 0.0, 1.0, -1.0);
    uint2 u = uint2(round(saturate(e * 0.5 + 0.5) * 4095.0));
    return u.x | (u.y << 12u);
}

// The top 16 bits of a 32-bit float, bfloat16, with 32-bit bit math.
uint PackTop16(float v) { return asuint(v) >> 16u; }

float UnpackTop16(uint p) { return asfloat((p & 65535u) << 16u); }

// The row of a surface that a material gave at a fragment, as the light of its layer reads it: its first four words and
// the next three. LoadLayerPoint of DeferredRendering/Layers.slang reads the depth, the normal and the mesh flags of
// the first four.
void PackRow(float depth, MaterialSurface surface, uint mesh_flags, out uint4 first, out uint3 second)
{
    StandardMaterial material = surface.material;
    uint flags = (material.flags & STANDARD_MATERIAL_FLAGS_ALPHA_MODE_RESERVED_BITS) >> 29u;
    if ((material.flags & STANDARD_MATERIAL_FLAGS_ATTENUATION_ENABLED_BIT) != 0u)
        flags |= ROW_ATTENUATION_BIT;
    if ((mesh_flags & MESH_FLAGS_POROUS_BIT) != 0u)
        flags |= ROW_POROUS_BIT;

    uint ior = uint(round(saturate((material.ior - 1.0) / (MAX_IOR - 1.0)) * 255.0));
    uint3 attenuation = uint3(round(saturate(material.attenuation_color.rgb) * float3(31.0, 63.0, 31.0)));
    first = uint4(
        asuint(depth),
        PackUnorm4(float4(EncodeGamma(material.base_color.rgb), material.base_color.a)),
        PackNormal(surface.N) | (ior << 24u),
        PackUnorm4(float4(material.perceptual_roughness, material.metallic, material.reflectance.r, 0.0))
            | (flags << 24u));
    second = uint3(
        PackRgb9e5(material.emissive.rgb),
        uint(round(saturate(material.specular_transmission) * 255.0))
            | (uint(round(saturate(material.diffuse_transmission) * 255.0)) << 8u)
            | (attenuation.r << 16u) | (attenuation.g << 21u) | (attenuation.b << 27u),
        PackTop16(material.thickness) | (PackTop16(material.attenuation_distance) << 16u));
}

// The surface of a layer's row, with its depth. head is the row as index + 1, not 0.
MaterialSurface LoadLayerRow(TransparencyConstants list, uint head, out float depth)
{
    uint4 first = list.rows.Load<uint4>((head - 1u) * ROW_BYTES);
    uint4 second = list.rows.Load<uint4>((head - 1u) * ROW_BYTES + 16u);
    depth = asfloat(first.x);
    float4 base = UnpackUnorm4(first.y);
    float4 props = UnpackUnorm4(first.w);
    uint flags = first.w >> 24u;
    MaterialSurface surface;
    surface.material = standard_material_new();
    surface.material.base_color = float4(DecodeGamma(base.rgb), base.a);
    surface.material.perceptual_roughness = props.r;
    surface.material.metallic = props.g;
    surface.material.reflectance = float3(props.b);
    surface.material.ior = 1.0 + float(first.z >> 24u) / 255.0 * (MAX_IOR - 1.0);
    surface.material.emissive = float4(UnpackRgb9e5(second.x), 1.0);
    surface.material.specular_transmission = float(second.y & 255u) / 255.0;
    surface.material.diffuse_transmission = float((second.y >> 8u) & 255u) / 255.0;
    surface.material.attenuation_color = float4(
        float3((second.y >> 16u) & 31u, (second.y >> 21u) & 63u, second.y >> 27u) / float3(31.0, 63.0, 31.0), 1.0);
    surface.material.thickness = UnpackTop16(second.z);
    surface.material.attenuation_distance = UnpackTop16(second.z >> 16u);
    surface.material.flags = (flags & 7u) << 29u;
    if ((flags & ROW_ATTENUATION_BIT) != 0u)
        surface.material.flags |= STANDARD_MATERIAL_FLAGS_ATTENUATION_ENABLED_BIT;
    // A glass's occlusion is not in the row.
    surface.occlusion = 1.0;
    surface.N = UnpackNormal(first.z);
    return surface;
}

// Appends the row of a transmissive or transparent fragment to its pixel's list. The header's x is the view's draw
// constants, its y the transparency constants. The draw tests the opaque depth, so a fragment behind it never runs.
[shader("pixel")]
[earlydepthstencil]
public void DrawTransparencyPixel<TMaterial : IMaterial>(MeshVaryings in, bool is_front : SV_IsFrontFace)
{
    ShadingConstants constants = LoadShadingConstants();
    TransparencyConstants list = LoadConstants<TransparencyConstants>(GetPassHeader().y);
    GpuView view = LoadView(constants.draw);
    WorldConstants world = LoadWorld(constants.draw);
    GpuInstance instance = world.instances[in.instance_index];
    MaterialSurface surface = EvaluateMaterial<TMaterial>(view, world, instance, in, is_front);
    if (surface.material.base_color.a <= 0.0 && surface.material.specular_transmission <= 0.0)
        return;

    // A failure of the instance's model, material or texture flashes over its surface, with its text.
    ApplyFailure(view, world, instance, in.position.xy, constants.time_sec, surface);

    // Bevy's pbr_input_from_standard_material: the thickness is scaled for a mesh that is squished.
    surface.material.thickness *= length(mul((float3x3)instance.world_from_local, surface.N));

    uint row = list.counters.InterlockedAdd(0u, 1u);
    if (row >= list.row_capacity)
    {
        list.counters.InterlockedAdd(4u, 1u);
        return;
    }

    uint2 pixel = uint2(in.position.xy);
    uint next = list.heads.InterlockedExchange((pixel.y * list.width + pixel.x) * 4u, row + 1u);
    uint4 first;
    uint3 second;
    PackRow(in.position.z, surface, instance.flags, first, second);
    list.rows.Store<uint4>(row * ROW_BYTES, first);
    list.rows.Store<uint4>(row * ROW_BYTES + 16u, uint4(second, next));

    // The first row of a tile's first pixel puts the tile in the list.
    if (next != 0u)
        return;

    uint tile = GetLayerTile(list, pixel);
    if (list.tile_counts.InterlockedAdd(tile * 4u, 1u) == 0u)
    {
        list.tiles.Store<uint>(TILES_START + list.tiles.InterlockedAdd(0u, 1u) * 4u, tile);
        list.tiles.InterlockedAdd(20u, 1u);
    }
}

// Whether a pixel of the resolve's tile has two layers.
groupshared uint s_has_far;

// Keeps the LAYER_COUNT nearest rows of each pixel of a touched tile as its layers, and empties its list. One group for
// each tile in the list. A tile with a pixel of two layers goes in the far layer's list.
[shader("compute")]
[numthreads(8, 8, 1)]
public void ResolveLayers(uint3 group : SV_GroupID, uint3 lane : SV_GroupThreadID, uint index : SV_GroupIndex)
{
    TransparencyConstants list = LoadConstants<TransparencyConstants>(GetPassHeader().x);
    uint tile = list.tiles.Load<uint>(TILES_START + group.x * 4u);
    uint2 pixel = GetTileCoordinates(list, tile) * TILE_SIZE + lane.xy;
    if (index == 0u)
        s_has_far = 0u;
    GroupMemoryBarrierWithGroupSync();
    if (pixel.x < list.width && pixel.y < list.height && ResolvePixel(list, pixel))
        InterlockedOr(s_has_far, 1u);
    GroupMemoryBarrierWithGroupSync();
    if (index == 0u && s_has_far != 0u)
    {
        list.tiles.Store<uint>(GetFarTilesStart(list) + list.tiles.InterlockedAdd(48u, 1u) * 4u, tile);
        list.tiles.InterlockedAdd(36u, 1u);
    }
}

// Keeps the layers of one pixel and empties its list, and tells whether it has two layers.
bool ResolvePixel(TransparencyConstants list, uint2 pixel)
{
    uint screen = pixel.y * list.width + pixel.x;
    uint near = 0u;
    uint far = 0u;
    float near_depth = 0.0;
    float far_depth = 0.0;
    uint count = 0u;
    uint head = list.heads.Load<uint>(screen * 4u);
    // The whole list, as Bevy's resolve walks it: each row's next is a row that the same frame appended before it.
    while (head != 0u)
    {
        uint next = list.rows.Load<uint>((head - 1u) * ROW_BYTES + 28u);
        // A larger reverse depth is nearer.
        float depth = asfloat(list.rows.Load<uint>((head - 1u) * ROW_BYTES));
        if (near == 0u || depth > near_depth)
        {
            far = near;
            far_depth = near_depth;
            near = head;
            near_depth = depth;
        }
        else if (far == 0u || depth > far_depth)
        {
            far = head;
            far_depth = depth;
        }

        count++;
        head = next;
    }

    list.heads.Store<uint>(screen * 4u, 0u);
    list.layers.Store<uint2>(screen * 8u, uint2(near, far));
    if (count > LAYER_COUNT)
        list.counters.InterlockedMax(8u, count);
    return far != 0u;
}

// Copies the picture of each tile with a pixel of two layers into the near layer's background, after the far layer drew
// there: the rest of the background is the picture already. One group for each tile in the far layer's list. The
// header's x is the transparency constants, y the picture, z the background.
[shader("compute")]
[numthreads(8, 8, 1)]
public void CopyFarTiles(uint3 group : SV_GroupID, uint3 lane : SV_GroupThreadID)
{
    TransparencyConstants list = LoadConstants<TransparencyConstants>(GetPassHeader().x);
    uint tile = list.tiles.Load<uint>(GetFarTilesStart(list) + group.x * 4u);
    uint2 pixel = GetTileCoordinates(list, tile) * TILE_SIZE + lane.xy;
    if (pixel.x >= list.width || pixel.y >= list.height)
        return;

    TextureRef picture = { GetPassHeader().y };
    StorageRef background = { GetPassHeader().z, 0u };
    background.Store(pixel, picture.Load(pixel, 0u));
}

// The DeferredRendering.LayerCount debug view: black where a pixel has no layer, green for one, red for two. The
// header's x is the transparency constants.
[shader("pixel")]
public float4 DrawLayerCountPixel(float4 position : SV_Position) : SV_Target0
{
    TransparencyConstants list = LoadConstants<TransparencyConstants>(GetPassHeader().x);
    uint2 pixel = uint2(position.xy);
    if (!IsLayerTileTouched(list, pixel))
        return float4(0.0, 0.0, 0.0, 1.0);

    uint2 layers = LoadLayerHeads(list, pixel);
    if (layers.y != 0u)
        return float4(1.0, 0.0, 0.0, 1.0);

    return layers.x != 0u ? float4(0.0, 1.0, 0.0, 1.0) : float4(0.0, 0.0, 0.0, 1.0);
}

// The square of a tile, which a layer's draw draws as two triangles: one instance for each tile in the layer's list,
// clipped to the view. The near layer draws each touched tile, the far one each tile with a pixel of two layers.
[shader("vertex")]
public float4 DrawLayerTileVertex(uint vertex_index : SV_VertexID, uint instance_id : SV_VulkanInstanceID) : SV_Position
{
    TransparencyConstants list = LoadConstants<TransparencyConstants>(GetPassHeader().y);
    uint start = GetPassHeader().z == 0u ? TILES_START : GetFarTilesStart(list);
    uint tile = list.tiles.Load<uint>(start + instance_id * 4u);
    // The corners of the two triangles: 0 1 2 and 2 1 3 of the square.
    static const uint2 CORNERS[6] = { uint2(0, 0), uint2(1, 0), uint2(0, 1), uint2(0, 1), uint2(1, 0), uint2(1, 1) };
    uint2 corner = (GetTileCoordinates(list, tile) + CORNERS[vertex_index]) * TILE_SIZE;
    // Clip space as DrawFullscreenVertex in Core/Output.slang has it: y is up, so the top of the view is 1.
    float2 uv = min(float2(corner), float2(list.width, list.height)) / float2(list.width, list.height);
    return float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
}

// Lights one layer of each pixel of a touched tile and composes it over the picture behind it, which the pass reads as
// the transmission's background: Bevy's forward shading of a sorted surface, with the blend of its alpha mode. The
// header's x is the view's draw constants with the background, y the transparency constants, z the layer, 0 for the
// nearest.
[shader("pixel")]
public float4 DrawLayerPixel(float4 position : SV_Position) : SV_Target0
{
    ShadingConstants constants = LoadShadingConstants();
    TransparencyConstants list = LoadConstants<TransparencyConstants>(GetPassHeader().y);
    uint2 pixel = uint2(position.xy);
    uint2 layers = LoadLayerHeads(list, pixel);
    uint head = GetPassHeader().z == 0u ? layers.x : layers.y;
    if (head == 0u)
        discard;

    float depth;
    MaterialSurface surface = LoadLayerRow(list, head, depth);
    GpuView view = LoadView(constants.draw);
    GpuLights lights = LoadLights(constants);
    float4 frag_coord = float4(position.xy, depth, 1.0);
    float3 world_position = get_world_position(view, int2(pixel), depth);
    float4 color = ShadePoint(constants, view, lights, frag_coord, world_position, surface, GetPassHeader().z + 1u);

    // The blend that the sorted pass's pipeline gave each alpha mode, on ShadePoint's premultiplied colour: none for an
    // opaque one, the multiply, or the premultiplied blend.
    float3 behind = constants.features.transmission.background.Load(int2(pixel), 0).rgb;
    uint alpha_mode = surface.material.flags & STANDARD_MATERIAL_FLAGS_ALPHA_MODE_RESERVED_BITS;
    if (alpha_mode == STANDARD_MATERIAL_FLAGS_ALPHA_MODE_MULTIPLY)
        return float4(color.rgb * behind + (1.0 - color.a) * behind, 1.0);
    if (alpha_mode == STANDARD_MATERIAL_FLAGS_ALPHA_MODE_OPAQUE || alpha_mode == STANDARD_MATERIAL_FLAGS_ALPHA_MODE_MASK)
        return float4(color.rgb, 1.0);

    return float4(color.rgb + (1.0 - color.a) * behind, 1.0);
}
