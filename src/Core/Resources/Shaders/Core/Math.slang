// Numbers that many modules need: the constants of a circle, guarded normalisation, the luminance and the curves of a
// colour, the view z of a depth, an orthonormal basis, the basis of an orthographic view, the rotation of a quaternion,
// and the texel of a downsample thread. GetOrthonormalBasis, quat_rotate and GetDownsampleTexel are ports of Bevy
// v0.20.1, used under MIT, and get_frame_basis is a port of Godot-Octahedral-Impostors, commit 2275417f, MIT
// (THIRD-PARTY-NOTICES.md).
//
// Changes from the sources:
// - GetOrthonormalBasis gives the basis as the rows of its matrix, where Bevy's has it as columns.
// - GetDownsampleTexel adds the offset of each 8 by 8 quarter, which the callers of Bevy's function add.
// - get_frame_basis is the part of SpriteProjection that makes the basis, with a case for a view from straight above.
module "Magic/Core/Math";

public static const float Pi = 3.14159265358979f;
public static const float TwoPi = 6.28318530717959f;
public static const float HalfPi = 1.57079632679490f;
public static const float Sqrt2 = 1.4142135623730951;

// The least length a vector is normalised at, and the least value a division is guarded with.
public static const float Epsilon = 1e-6f;

// v as a unit vector, or fallback when v is too short to have a direction.
public float3 NormalizeSafe(float3 v, float3 fallback)
{
    float length2 = dot(v, v);
    return length2 > Epsilon * Epsilon ? v * rsqrt(length2) : fallback;
}

// The luminance of a linear colour, with the coefficients of Rec. 709: ITU-R Recommendation BT.709-6 (2015), part 2,
// the luma equation 0.2126 R + 0.7152 G + 0.0722 B, here applied to linear values.
public float GetLuminance(float3 color)
{
    return dot(color, float3(0.2126, 0.7152, 0.0722));
}

// A linear colour on the gamma curve of 2.2, which is near the sRGB curve, so that 8 bits hold it.
public float3 EncodeGamma(float3 color)
{
    return pow(color, float3(1.0 / 2.2));
}

// The linear colour that EncodeGamma encoded.
public float3 DecodeGamma(float3 encoded)
{
    return pow(encoded, float3(2.2));
}

// The linear colour of an sRGB colour: the sRGB curve undone. The curve and its constants (0.04045, 12.92, 0.055, 1.055
// and 2.4) are those of IEC 61966-2-1:1999, "Default RGB colour space - sRGB".
public float3 DecodeSrgb(float3 encoded)
{
    return select(encoded <= 0.04045, encoded / 12.92, pow((encoded + 0.055) / 1.055, 2.4));
}

// The view z of a reversed depth with no far plane: the near plane over the depth. A depth of 0, the far plane, has
// no view z.
public float ToViewZ(float depth, float near)
{
    return near / depth;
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

// The right and the down of an orthographic view.
public struct FrameBasis
{
    public float3 x;
    public float3 y;
}

// The right (x) and the down (y) of an orthographic view whose direction from its centre to its camera is z: the basis
// of SpriteProjection of Godot-Octahedral-Impostors (addons/octahedral_impostors/materials/shaders/
// ImpostorShader.shader, MIT), with a case for a view from straight above as the source's for one from straight below.
// The occlusion bake (Shading/Occlusion.slang) and an octahedral impostor draw their views in it.
public FrameBasis get_frame_basis(float3 z)
{
    FrameBasis basis;
    basis.x = normalize(cross(float3(0.0, 1.0, 0.0), z));
    basis.y = normalize(cross(basis.x, z));
    // cross product doesnt work if we look directly from bottom
    if (z.y < -0.9999)
    {
        basis.x = float3(1.0, 0.0, 0.0);
        basis.y = float3(0.0, 0.0, -1.0);
    }
    // Nor from the top.
    if (z.y > 0.9999)
    {
        basis.x = float3(1.0, 0.0, 0.0);
        basis.y = float3(0.0, 0.0, 1.0);
    }

    return basis;
}

// Bevy's quat_rotate of crates/bevy_render/src/maths.wesl (v0.20.1, MIT or Apache-2.0, used under MIT): rotates a
// direction by a rotation quaternion q.
public float3 quat_rotate(float4 q, float3 dir)
{
    float3 t = 2.0 * cross(q.xyz, dir);
    return dir + q.w * t + cross(q.xyz, t);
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
