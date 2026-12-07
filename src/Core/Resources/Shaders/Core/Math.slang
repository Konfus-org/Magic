// Numbers that many modules need: the constants of a circle, guarded normalisation, an orthonormal basis, and the
// texel of a downsample thread. GetOrthonormalBasis and GetDownsampleTexel are ports of Bevy v0.20.1, used under MIT
// (THIRD-PARTY-NOTICES.md).
module "Core/Math";

public static const float Pi = 3.14159265358979f;
public static const float TwoPi = 6.28318530717959f;
public static const float HalfPi = 1.57079632679490f;

// The least length a vector is normalised at, and the least value a division is guarded with.
public static const float Epsilon = 1e-6f;

// v as a unit vector, or fallback when v is too short to have a direction.
public float3 NormalizeSafe(float3 v, float3 fallback)
{
    float length2 = dot(v, v);
    return length2 > Epsilon * Epsilon ? v * rsqrt(length2) : fallback;
}

// Bevy's orthonormalize of crates/bevy_render/src/maths.wesl (v0.20.1, MIT or Apache-2.0, used under MIT): a rotation
// whose rows are an orthonormal basis with z as its third row (Bevy's third column), from Duff et al., "Building an
// Orthonormal Basis, Revisited", JCGT 2017. mul(v, basis) takes a vector of the basis to the space that z is in, and
// mul(basis, v) takes it back.
public float3x3 GetOrthonormalBasis(float3 z)
{
    // copysign(1.0, z.z)
    float sign = asfloat((asuint(z.z) & 0x80000000u) | asuint(1.0));
    float a = -1.0 / (sign + z.z);
    float b = z.x * z.y * a;
    float3 x = float3(1.0 + sign * z.x * z.x * a, sign * b, -sign * z.x);
    float3 y = float3(b, sign + z.y * z.y * a, -z.y);
    return float3x3(x, y, z);
}

// The texel in a 16 by 16 tile that thread `index` of a 256-thread group reads, in the order of FidelityFX SPD's
// ARmpRed8x8: each quad of 4 threads in a row has a 2 by 2 square, so a wave can reduce a square with no shared
// memory. Bevy's remap_for_wave_reduction of crates/bevy_core_pipeline/src/mip_generation/downsample.wesl and
// experimental/downsample_depth.wesl (v0.20.1, MIT or Apache-2.0, used under MIT), with the offset of each 8 by 8
// quarter that their callers add.
public uint2 GetDownsampleTexel(uint index)
{
    uint a = index % 64u;
    uint x = (((a >> 2u) & 7u) & ~1u) | (a & 1u);
    uint y = (((a >> 3u) & 7u) & ~3u) | ((a >> 1u) & 3u);
    return uint2(x + 8u * ((index >> 6u) % 2u), y + 8u * (index >> 7u));
}
