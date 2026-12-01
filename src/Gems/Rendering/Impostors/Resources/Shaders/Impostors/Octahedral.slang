// The octahedral grid of an impostor's views: a port of the GLSL functions of wojtekpil and K. S. Ernest (iFire) Lee's
// Godot-Octahedral-Impostors, addons/octahedral_impostors/materials/shaders/ImpostorShader.shader, MIT
// (THIRD-PARTY-NOTICES.md): VecToSphereOct, VecToHemiSphereOct, OctaSphereEnc, OctaHemiSphereEnc, FrameXYToRay,
// SpriteProjection and quadBlendWieghts, and the frame picking and the UVs of its vertex() and blendedColor().
//
// Changes from the source:
// - The view's basis is one function, GetFrameBasis, that the bake and the draw both call: SpriteProjection's x and y.
//   The bake's camera of addons/octahedral_impostors/scripts/impostor_baker.gd looks at the pivot with Godot's
//   look_at, so its basis is Godot's; here the bake projects with GetFrameBasis, so that a texel of a view and the point
//   of the quad that shows it agree by construction.
// - Magic's clip space has y up, as Godot's has, and a texture's rows go down: a view's v is 0 at its top, as
//   SpriteProjection's y points down.
module "Impostors/Octahedral";

// Godot's VecToSphereOct: a unit direction to the octahedron over the whole sphere, in [-1, 1]^2.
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

// Godot's VecToHemiSphereOct: a unit direction to the octahedron over the upper half of the sphere, in [-1, 1]^2.
public float2 vec_to_hemisphere_oct(float3 pivot_to_camera)
{
    float3 octant = sign(pivot_to_camera);

    //  |x| + |y| + |z| = 1
    float sum = dot(pivot_to_camera, octant);
    float3 octahedron = pivot_to_camera / sum;

    return float2(octahedron.x + octahedron.z, octahedron.z - octahedron.x);
}

public float2 vector_to_grid(float3 vec, bool is_full_sphere)
{
    return is_full_sphere ? vec_to_sphere_oct(vec) : vec_to_hemisphere_oct(vec);
}

// Godot's OctaSphereEnc.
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

// Godot's OctaHemiSphereEnc.
public float3 octa_hemisphere_enc(float2 coord)
{
    float3 position = float3(coord.x - coord.y, 0.0, -1.0 + coord.x + coord.y);
    float2 absolute = abs(position.xz);
    position.y = 1.0 - absolute.x - absolute.y;

    return position;
}

public float3 grid_to_vector(float2 coord, bool is_full_sphere)
{
    return is_full_sphere ? octa_sphere_enc(coord) : octa_hemisphere_enc(coord);
}

// Godot's FrameXYToRay: the unit direction from the pivot to the camera of a view of the grid.
public float3 frame_xy_to_ray(float2 frame, float2 frame_count_minus_one, bool is_full_sphere)
{
    // divide frame x y by framecount minus one to get 0-1
    float2 f = frame.xy / frame_count_minus_one;
    return normalize(grid_to_vector(f, is_full_sphere));
}

// The right (x) and the down (y) of the view whose direction from the pivot to the camera is z: SpriteProjection's.
public void get_frame_basis(float3 z, out float3 x, out float3 y)
{
    x = normalize(cross(float3(0.0, 1.0, 0.0), z));
    y = normalize(cross(x, z));
    // cross product doesnt work if we look directly from bottom
    if (z.y < -0.9999)
    {
        x = float3(1.0, 0.0, 0.0);
        y = float3(0.0, 0.0, -1.0);
    }
    // Nor from the top, where the hemisphere's grid has a view.
    if (z.y > 0.9999)
    {
        x = float3(1.0, 0.0, 0.0);
        y = float3(0.0, 0.0, 1.0);
    }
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

// Godot's quadBlendWieghts: the weights of the three views of the grid's triangle that holds coords, and in w which
// triangle of the cell it is.
public float4 quad_blend_weights(float2 coords)
{
    float4 res;
    /* 0 0 0
    0 0 0
    1 0 0 */
    res.x = min(1.0 - coords.x, 1.0 - coords.y);
    /* 1 0 0
    0 0 0
    0 0 1 */
    res.y = abs(coords.x - coords.y);
    /* 0 0 1
    0 0 0
    0 0 0 */
    res.z = min(coords.x, coords.y);
    /* 0 0 0
    0 0 1
    0 1 1 */
    res.w = ceil(coords.x - coords.y);
    res.xyz /= (res.x + res.y + res.z);
    return res;
}

// The second view of the blend, from the first: blendedColor's mix(vec2(0, 1), vec2(1, 0), quad_blend_weights.w).
public float2 get_second_frame(float2 grid_floor, float4 weights)
{
    return grid_floor + lerp(float2(0.0, 1.0), float2(1.0, 0.0), weights.w);
}
