// The cube of the world's light around a camera. Each face is the HDR picture of a capture view that looks along the
// face's axis with a field of view of 90 degrees, so a texel of the face has the direction that sample_cube_dir
// (DeferredRendering/CubeFaces.slang) gives it. The faces lie side by side in a 2D texture in the order of a cube
// texture, +X, -X, +Y, -Y, +Z, -Z, as the sky's environment does (Sky/README.md, "The maps").
module "SSCMReflections/Cube";
import Core.Heap;
import Core.Pass;
import DeferredRendering.Layers;

// The most that a half float holds, which the sky cube clamps to as well.
static const float MAX_HALF = 65504.0;

// Copies a capture view's picture into its face of the cube, in nits: the picture holds the light times the view's
// exposure. The picture is a whole number of times larger than the face along each edge, and each texel of the face is
// the mean of its block of the picture, which smooths the steps of the edges. The pass header: x the heap id of the
// picture, y of the cube, z the face, w 1 / the exposure as the bits of a float.
[shader("compute")]
[numthreads(8, 8, 1)]
public void CopyCubeFace(uint3 id : SV_DispatchThreadID)
{
    GpuConstants header = GetPassHeader();
    TextureRef picture = { header.x };
    StorageRef cube = { header.y, 0u };
    uint face_size = cube.GetSize().y;
    if (any(id.xy >= face_size))
        return;

    uint scale = max(picture.GetSize(0u).y / face_size, 1u);
    float3 light = float3(0.0);
    for (uint y = 0u; y < scale; y++)
    {
        for (uint x = 0u; x < scale; x++)
        {
            light += picture.Load(id.xy * scale + uint2(x, y), 0u).rgb;
        }
    }

    light *= asfloat(header.w) / float(scale * scale);
    cube.Store(uint2(header.z * face_size + id.x, id.y), float4(min(light, float3(MAX_HALF)), 1.0));
}

// The SSCMReflections.Faces debug view: the six faces in a grid of three by two over the picture, +X, -X and +Y on
// top, times the view's exposure. The pass header: x the heap id of the cube, y of the picture to write, z the
// exposure as the bits of a float.
[shader("compute")]
[numthreads(8, 8, 1)]
public void ShowCubeFaces(uint3 id : SV_DispatchThreadID)
{
    GpuConstants header = GetPassHeader();
    TextureRef cube = { header.x };
    StorageRef target = { header.y, 0u };
    uint2 size = target.GetSize();
    if (any(id.xy >= size))
        return;

    uint face_size = cube.GetSize(0u).y;
    uint2 cell = min(id.xy * uint2(3u, 2u) / size, uint2(2u, 1u));
    uint face = cell.y * 3u + cell.x;
    float2 local = (float2(id.xy) + 0.5) * float2(3.0, 2.0) / float2(size) - float2(cell);
    uint2 texel = min(uint2(local * float(face_size)), uint2(face_size - 1u));
    float3 light = cube.Load(uint2(face * face_size + texel.x, texel.y), 0u).rgb * asfloat(header.z);
    target.Store(id.xy, float4(light, 1.0));
}

// The twin of NeedConstants in Constants.cs.
struct NeedConstants
{
    TextureRef depth;
    TextureRef albedo;
    uint layers;
    uint pixels;
    float max_perceptual_roughness;
}

// The pixels of the group that read the cube.
groupshared uint g_needing;

// Counts the pixels of the camera's view whose solid surface or glass reads the cube: a surface smoother than the
// roughness from which the cube's light is gone, of whose specular light the screen-space reflections leave some (the
// alpha of the EnvironmentVisibility image, one layer for the solid surface and one for each glass). A group adds its
// count to the buffer once. The pass header: x the heap id of the constants, then y, z and w the table, the slot and
// the write of the EnvironmentVisibility image.
[shader("compute")]
[numthreads(8, 8, 1)]
public void CountReflectingPixels(uint3 id : SV_DispatchThreadID, uint index : SV_GroupIndex)
{
    GpuConstants header = GetPassHeader();
    NeedConstants constants = LoadConstants<NeedConstants>(header.x);
    ImageRef visibility = { header.y, header.z, header.w, 0u };
    if (index == 0u)
        g_needing = 0u;

    GroupMemoryBarrierWithGroupSync();
    uint2 size = constants.depth.GetSize(0u);
    if (all(id.xy < size))
    {
        float depth = constants.depth.Load(id.xy, 0u).r;
        float roughness = constants.albedo.Load(id.xy, 0u).a;
        bool isNeeding =
            depth > 0.0 && roughness < constants.max_perceptual_roughness && visibility.Load(id.xy, 0u).a > 0.0;
        for (uint layer = 0u; layer < LAYER_COUNT && !isNeeding; layer++)
        {
            float layer_roughness;
            isNeeding = LoadLayerRoughness(constants.layers, id.xy, layer, layer_roughness)
                && layer_roughness < constants.max_perceptual_roughness
                && visibility.Load(id.xy, layer + 1u).a > 0.0;
        }

        if (isNeeding)
            InterlockedAdd(g_needing, 1u);
    }

    GroupMemoryBarrierWithGroupSync();
    if (index == 0u && g_needing > 0u)
    {
        BufferRef pixels = { constants.pixels };
        pixels.InterlockedAdd(0u, g_needing);
    }
}
