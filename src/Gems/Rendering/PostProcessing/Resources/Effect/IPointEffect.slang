// The point effect contract: an effect that holds at each point of the world inside a Volume of Core, such as the
// sky's light in a room. A module implements it in a struct named for its file, whose fields are the effect's params
// by name: numbers alone, at most 64 bytes laid out scalar. A .mat names the module and sets the params, and a
// PostProcessing component beside a Volume names the .mat. A shader that applies the effect reads its params at a
// point with GetPointEffect, and mixes them into its own value by the weight.
//
// The design is Unity HDRP's local Volume, its blend distance and its priority, applied at each point as Unreal's
// lighting volumes are, not at the camera. Neither source's code is used: the blend below is written from HDRP's docs
// (the link is in Core's Volume.cs).
module "PostProcessing/Effect/IPointEffect";

import Magic.Core.Heap;

// The contract is IDefaultInitializable, so that the renderer can make the struct with its initializers: a param that
// a .mat leaves out takes the initializer of its field, or 0 with none.
public interface IPointEffect : IDefaultInitializable
{
}

// The twin of GpuVolume in GpuVolume.cs: where a volume is.
public struct GpuVolume
{
    // The rows of the matrix from the world to the volume's own space, in metres, with its centre at 0: its rotation
    // and its position, with no scale.
    public float4 local_from_world[3];
    // xyz: half the size of the volume's box in metres. w: the blend distance in metres.
    public float4 half_size_and_blend;
    // 0 everywhere, otherwise 1 plus the VolumeShape of Core: 1 a box, 2 a sphere.
    public uint shape;
}

public extension GpuVolume
{
    // The weight of the volume at a point: 1 at the blend distance or more inside, down to 0 at the surface. The same
    // as Volume.GetWeight of Core.
    public float GetWeight(float3 world_position)
    {
        float4 point = float4(world_position, 1.0);
        float3 local = float3(dot(local_from_world[0], point), dot(local_from_world[1], point),
            dot(local_from_world[2], point));
        float3 half_size = half_size_and_blend.xyz;
        float depth;
        if (shape == 2u)
        {
            // A stretched sphere: exact along its shortest axis.
            depth = (1.0 - length(local / half_size)) * min(half_size.x, min(half_size.y, half_size.z));
        }
        else
        {
            float3 inside = half_size - abs(local);
            depth = min(inside.x, min(inside.y, inside.z));
        }

        float blend = half_size_and_blend.w;
        return blend > 0.0 ? saturate(depth / blend) : (depth >= 0.0 ? 1.0 : 0.0);
    }
}

// The twin of GpuPointEffects in GpuPointEffects.cs: the rows of one effect that a view sees, in order of priority,
// the lowest first. Each row is a GpuVolume, then the 64 bytes of the effect's params.
public struct GpuPointEffects
{
    public BufferRef rows;
    public uint first;
    public uint count;
}

// The params of an effect at a point, and how much of the effect holds there: 0 outside every volume that has it.
public struct PointEffect<T>
{
    public T value;
    public float weight;
}

// The 64 bytes of an effect's params, as numbers that blend. Its size is the twin of PointParamsBytes in
// VolumeEffects.cs.
struct PointEffectParams
{
    float4 first;
    float4 second;
    float4 third;
    float4 fourth;
}

// The effect at a point after the volumes of the view: each moves the params towards its own by its weight, in order,
// as a stack of layers does. The value is the blend of the volumes alone, so that
// lerp(the value outside, effect.value, effect.weight) is what holds at the point.
public PointEffect<T> GetPointEffect<T : IPointEffect>(GpuPointEffects effects, float3 world_position)
{
    PointEffectParams blended = { float4(0.0), float4(0.0), float4(0.0), float4(0.0) };
    float total = 0.0;
    for (uint i = 0u; i < effects.count; i++)
    {
        uint offset = (effects.first + i) * (sizeof(GpuVolume) + sizeof(PointEffectParams));
        float weight = effects.rows.Load<GpuVolume>(offset).GetWeight(world_position);
        if (weight <= 0.0)
            continue;

        // This layer covers its weight of what the layers under it left, and takes that part of the total.
        PointEffectParams own = effects.rows.Load<PointEffectParams>(offset + sizeof(GpuVolume));
        total += weight * (1.0 - total);
        float part = weight / total;
        blended.first = lerp(blended.first, own.first, part);
        blended.second = lerp(blended.second, own.second, part);
        blended.third = lerp(blended.third, own.third, part);
        blended.fourth = lerp(blended.fourth, own.fourth, part);
    }

    PointEffect<T> effect;
    effect.value = reinterpret<T>(blended);
    effect.weight = total;
    return effect;
}
