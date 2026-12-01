// The volumes that scale the sky's light inside them: the Volume and SkyOcclusionVolume components of Core, which
// ForwardRendering uploads in order of priority, the lowest first.
//
// The design is Unity HDRP's local Volume, its blend distance and its priority, applied at each point as Unreal's
// lighting volumes are, not at the camera. Neither source's code is used: the blend below is written from HDRP's docs.
module "ForwardRendering/SkyVolumes";
import Core.Heap;
import ForwardRendering.View;

// The twin of GpuSkyVolume in GpuRows.cs.
public struct SkyVolume
{
    // The rows of the matrix from the world to the box's own space, in metres, with its centre at 0: its rotation and
    // its position, with no scale.
    public float4 local_from_world[3];
    // xyz: half the size of the box in metres. w: the blend distance in metres.
    public float4 half_size_and_blend;
    // x: the part of the sky's diffuse light inside; y: the part of its specular light; zw: unused.
    public float4 values;
}

// The parts of the sky's diffuse and specular light at a point, and the largest weight of the volumes it is in.
public struct SkyVolumeLight
{
    public float diffuse;
    public float specular;
    public float weight;
}

// The sky's light at a point after the view's volumes: each moves it towards its own value by its weight, in order.
public SkyVolumeLight get_sky_volumes(GpuView view, float3 world_position)
{
    ArrayRef<SkyVolume> volumes = { view.sky_volumes };
    float4 point = float4(world_position, 1.0);
    SkyVolumeLight light = { 1.0, 1.0, 0.0 };
    for (uint i = 0u; i < view.sky_volume_count; i++)
    {
        // The weight of the volume at the point: 1 at the blend distance or more inside, down to 0 at a face.
        SkyVolume volume = volumes[i];
        float3 local = float3(dot(volume.local_from_world[0], point), dot(volume.local_from_world[1], point),
            dot(volume.local_from_world[2], point));
        float3 inside = volume.half_size_and_blend.xyz - abs(local);
        float depth = min(inside.x, min(inside.y, inside.z));
        float blend = volume.half_size_and_blend.w;
        float weight = blend > 0.0 ? saturate(depth / blend) : (depth >= 0.0 ? 1.0 : 0.0);

        light.diffuse = lerp(light.diffuse, volume.values.x, weight);
        light.specular = lerp(light.specular, volume.values.y, weight);
        light.weight = max(light.weight, weight);
    }

    return light;
}
