// The point effect contract: an effect that holds at each point of the world inside a Volume of Core, such as the
// ambient light of a room. A module implements it in a struct named for its file, whose fields are the effect's params
// by name: numbers alone, at most 64 bytes laid out scalar. A .mat names the module and sets the params, and a
// PostProcessing component beside a Volume names the .mat. A shader that applies the effect reads its params at a
// point with GetPointEffect, and mixes them into its own value by the weight.
//
// The design is Unity HDRP's local Volume, its blend distance and its priority, applied at each point as Unreal's
// lighting volumes are, not at the camera. Neither source's code is used: the blend below is written from HDRP's docs.
module "Effect/IPointEffect";

import Core.Heap;

public interface IPointEffect
{
}

// The twin of GpuVolume in the renderer: where a volume is.
public struct GpuVolume
{
    // The rows of the matrix from the world to the volume's own space, in metres, with its centre at 0: its rotation
    // and its position, with no scale.
    public float4 localFromWorld[3];
    // xyz: half the size of the volume's box in metres. w: the blend distance in metres.
    public float4 halfSizeAndBlend;
    // The VolumeShape of Core: 0 a box, 1 a sphere, 2 a convex shape.
    public uint shape;
    // Where the planes of a convex shape start in the buffer of the row, in bytes, and how many there are. Each is a
    // float4: xyz its normal out of the shape, w its offset, in the volume's own space.
    public uint firstPlane;
    public uint planeCount;
    public uint pad;

    // The weight of the volume at a point: 1 at the blend distance or more inside, down to 0 at the surface. The same
    // as Volume.GetWeight of Core. rows is the buffer that the volume's row is in.
    public float GetWeight(BufferRef rows, float3 worldPosition)
    {
        float4 point = float4(worldPosition, 1.0);
        float3 local = float3(dot(localFromWorld[0], point), dot(localFromWorld[1], point),
            dot(localFromWorld[2], point));
        float3 halfSize = halfSizeAndBlend.xyz;
        float depth;
        if (shape == 1u)
        {
            // A stretched sphere: exact along its shortest axis.
            depth = (1.0 - length(local / halfSize)) * min(halfSize.x, min(halfSize.y, halfSize.z));
        }
        else if (shape == 2u)
        {
            depth = planeCount > 0u ? 1.0e30 : -1.0;
            for (uint i = 0u; i < planeCount; i++)
            {
                float4 plane = rows.Load<float4>(firstPlane + i * 16u);
                depth = min(depth, -(dot(plane.xyz, local) + plane.w));
            }
        }
        else
        {
            float3 inside = halfSize - abs(local);
            depth = min(inside.x, min(inside.y, inside.z));
        }

        float blend = halfSizeAndBlend.w;
        return blend > 0.0 ? saturate(depth / blend) : (depth >= 0.0 ? 1.0 : 0.0);
    }
}

// The twin of GpuPointEffects in the renderer: the rows of one effect that a view sees, in order of priority, the
// lowest first. Each row is a GpuVolume, then the 64 bytes of the effect's params. The planes of the convex volumes come after the
// rows.
public struct PointEffectsRef
{
    public uint rows;
    public uint first;
    public uint count;
}

// The params of an effect at a point, and how much of the effect holds there: 0 outside every volume that has it.
public struct PointEffect<T>
{
    public T value;
    public float weight;
}

// The 64 bytes of an effect's params, as numbers that blend.
struct PointEffectParams
{
    float4 a;
    float4 b;
    float4 c;
    float4 d;
}

static const uint VolumeBytes = 80u;
static const uint RowBytes = 144u;

// The effect at a point after the volumes of the view: each moves the params towards its own by its weight, in order,
// as a stack of layers does. The value is the blend of the volumes alone, so that
// lerp(the value outside, effect.value, effect.weight) is what holds at the point.
public PointEffect<T> GetPointEffect<T : IPointEffect>(PointEffectsRef effects, float3 worldPosition)
{
    BufferRef rows = { effects.rows };
    PointEffectParams blended = { float4(0.0), float4(0.0), float4(0.0), float4(0.0) };
    float total = 0.0;
    for (uint i = 0u; i < effects.count; i++)
    {
        uint offset = (effects.first + i) * RowBytes;
        float weight = rows.Load<GpuVolume>(offset).GetWeight(rows, worldPosition);
        if (weight <= 0.0)
            continue;

        // This layer covers its weight of what the layers under it left, and takes that part of the total.
        PointEffectParams own = rows.Load<PointEffectParams>(offset + VolumeBytes);
        total += weight * (1.0 - total);
        float part = weight / total;
        blended.a = lerp(blended.a, own.a, part);
        blended.b = lerp(blended.b, own.b, part);
        blended.c = lerp(blended.c, own.c, part);
        blended.d = lerp(blended.d, own.d, part);
    }

    PointEffect<T> effect;
    effect.value = reinterpret<T>(blended);
    effect.weight = total;
    return effect;
}
