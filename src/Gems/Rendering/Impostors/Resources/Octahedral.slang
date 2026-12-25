// The octahedral grid of an impostor's views: a port of the GLSL functions of wojtekpil and K. S. Ernest (iFire) Lee's
// Godot-Octahedral-Impostors, addons/octahedral_impostors/materials/shaders/ImpostorShader.shader, MIT
// (THIRD-PARTY-NOTICES.md): VecToSphereOct, OctaSphereEnc, FrameXYToRay and SpriteProjection, and the UVs of its
// vertex() and blendedColor().
//
// Changes from the source:
// - The grid is always over the whole sphere: the source with its isFullSphere uniform on. A grid over the upper half
//   (VecToHemiSphereOct) drops the sign of y, so a camera below the pivot gets the view from as far above it: from
//   under a tree, the impostor shows the lit tops of the branches where the mesh shows their shaded undersides.
// - The view's basis is one function, get_frame_basis (Core/Math.slang), that the bake and the draw both call:
//   SpriteProjection's x and y. The bake's camera of addons/octahedral_impostors/scripts/impostor_baker.gd looks at
//   the pivot with Godot's look_at, so its basis is Godot's; here the bake projects with get_frame_basis, so that a
//   texel of a view and the point of the quad that shows it agree by construction.
// - Magic's clip space has y up, as Godot's has, and a texture's rows go down: a view's v is 0 at its top, as
//   SpriteProjection's y points down.
module "Impostors/Octahedral";
import Magic.Core.Math;

// The gamma that the albedo atlas holds its colours at, as the G-buffer keeps the albedo
// (DeferredRendering/GBuffer.slang): an 8-bit channel then has about 4 times the steps for a dark colour. The source
// stores the albedo linear.
public static const float ALBEDO_GAMMA = 2.2;

// Godot's VecToSphereOct: a unit direction to the octahedron over the whole sphere, in [-1, 1]^2. The lower half folds
// out to the corners.
public float2 vec_to_sphere_oct(float3 pivot_to_camera)
{
    float3 octant = sign(pivot_to_camera);

    //  |x| + |y| + |z| = 1
    float sum = dot(pivot_to_camera, octant);
    float3 octahedron = pivot_to_camera / sum;

    if (octahedron.y < 0.0)
    {
        float3 absolute = abs(octahedron);
        octahedron.xz = octant.xz * float2(1.0 - absolute.z, 1.0 - absolute.x);
    }
    return octahedron.xz;
}

// Godot's OctaSphereEnc: the point of the octahedron at coord in [0, 1]^2.
public float3 octa_sphere_enc(float2 coord)
{
    coord = (coord - 0.5) * 2.0;
    float3 position = float3(coord.x, 0.0, coord.y);
    float2 absolute = abs(position.xz);
    position.y = 1.0 - absolute.x - absolute.y;

    if (position.y < 0.0)
        position.xz = sign(position.xz) * float2(1.0 - absolute.y, 1.0 - absolute.x);
    return position;
}

// Godot's FrameXYToRay: the unit direction from the pivot to the camera of a view of the grid.
public float3 frame_xy_to_ray(float2 frame, float2 frame_count_minus_one)
{
    // divide frame x y by framecount minus one to get 0-1
    float2 f = frame.xy / frame_count_minus_one;
    return normalize(octa_sphere_enc(f));
}

// Godot's SpriteProjection: the point of the quad of a view at uv in [0, 1]^2, from the pivot, for a quad of size.
public float3 sprite_projection(float3 pivot_to_camera_ray_local, float2 size, float2 uv01)
{
    float3 x;
    float3 y;
    get_frame_basis(normalize(pivot_to_camera_ray_local), x, y);

    float2 uv = (uv01 - 0.5) * 2.0; //-1 to 1

    float2 vec_size = size * 0.5;
    return x * uv.x * vec_size.x + y * uv.y * vec_size.y;
}
