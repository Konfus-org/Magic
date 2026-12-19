// The direction of a texel of a face of the environment and of the filtered maps, whose six faces have the order and
// the UVs of dir_to_cube_uv (DeferredRendering/EnvironmentLight.slang).
//
// sample_cube_dir is a port of sample_cube_dir of crates/bevy_pbr/src/render/utils.wesl, Bevy v0.20.1, MIT or
// Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - Magic's world is left-handed, with +Y up and +Z forward: the axes of a cube texture. So the direction is a world
//   direction as it is.
// - get_bordered_cube_dir is not in Bevy. It gives the direction of a texel of a map whose faces have a border.
module "DeferredRendering/CubeFaces";

// Convert UV and face index to direction vector. A UV past 0 to 1 gives a direction past the face's edge.
public float3 sample_cube_dir(float2 uv, uint face)
{
    // Convert from [0,1] to [-1,1]
    float2 uvc = 2.0 * uv - 1.0;

    // Generate direction based on the cube face
    float3 dir;
    switch (face)
    {
    case 0u: dir = float3(1.0, -uvc.y, -uvc.x); break;  // +X
    case 1u: dir = float3(-1.0, -uvc.y, uvc.x); break;  // -X
    case 2u: dir = float3(uvc.x, 1.0, uvc.y); break;    // +Y
    case 3u: dir = float3(uvc.x, -1.0, -uvc.y); break;  // -Y
    case 4u: dir = float3(uvc.x, -uvc.y, 1.0); break;   // +Z
    case 5u: dir = float3(-uvc.x, -uvc.y, -1.0); break; // -Z
    default: dir = float3(0.0); break;
    }
    return normalize(dir);
}

// The direction of the centre of texel `texel` of the block of face `face` of a bordered map: the inverse of
// get_bordered_cube_uv of DeferredRendering/EnvironmentLight.slang. The border texels, at 0 and face_size + 1, look
// just past the face's edges.
public float3 get_bordered_cube_dir(uint2 texel, uint face, uint face_size)
{
    return sample_cube_dir((float2(texel) - 0.5) / float(face_size), face);
}
