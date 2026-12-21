// A face of the cube of a reflection probe. Each face is the HDR picture of a capture view that looks along the face's
// axis with a field of view of 90 degrees, so a texel of the face has the direction that sample_cube_dir
// (DeferredRendering/CubeFaces.slang) gives it. The faces lie side by side in a 2D texture in the order of a cube
// texture, +X, -X, +Y, -Y, +Z, -Z, as the sky's environment does (dir_to_cube_uv of
// DeferredRendering/EnvironmentLight.slang).
module "ProbeReflections/ProbeFace";
import Magic.Core.Heap;
import Magic.Core.Pass;

// The twin of CopyProbeFaceConstants in Renderer.cs.
struct CopyProbeFaceConstants
{
    TextureRef picture;
    uint cube;
    uint face;
    float nits_per_unit;
}

// Copies a capture view's picture into its face of the cube, in nits: the picture holds the light times the view's
// exposure. The picture is a whole number of times larger than the face along each edge, and each texel of the face is
// the mean of its block of the picture, which smooths the steps of the edges. The light is not clamped: the filter
// of the cube reads a bright point at the mip level of its sample's solid angle (filtered importance sampling, in
// DeferredRendering/EnvironmentFilter.slang), so the point does not make fireflies.
[shader("compute")]
[numthreads(8, 8, 1)]
public void CopyProbeFace(uint3 id : SV_DispatchThreadID)
{
    CopyProbeFaceConstants constants = LoadConstants<CopyProbeFaceConstants>();
    StorageRef cube = { constants.cube, 0u };
    uint face_size = cube.GetSize().y;
    if (any(id.xy >= face_size))
        return;

    uint scale = max(constants.picture.GetSize(0u).y / face_size, 1u);
    float3 light = float3(0.0);
    for (uint y = 0u; y < scale; y++)
    {
        for (uint x = 0u; x < scale; x++)
        {
            light += constants.picture.Load(id.xy * scale + uint2(x, y), 0u).rgb;
        }
    }

    light *= constants.nits_per_unit / float(scale * scale);
    uint2 texel = uint2(constants.face * face_size + id.x, id.y);
    cube.Store(texel, float4(light, 1.0));
}

// The ProbeReflections.Faces debug view: the six faces of a probe's cube in a grid of three by two over the picture,
// +X, -X and +Y on top. The light is times the view's exposure. The pass header: x the heap id of the cube, y of the
// picture to write, z the view's exposure as the bits of a float.
[shader("compute")]
[numthreads(8, 8, 1)]
public void ShowProbeFaces(uint3 id : SV_DispatchThreadID)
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
    float3 light = cube.Load(uint2(face * face_size + texel.x, texel.y), 0u).rgb;
    target.Store(id.xy, float4(light * asfloat(header.z), 1.0));
}
