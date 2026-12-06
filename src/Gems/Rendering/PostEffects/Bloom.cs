// Ported from Bevy's crates/bevy_post_process/src/bloom/ (mod.rs, settings.rs, upsampling_pipeline.rs), Bevy v0.20.1,
// MIT or Apache-2.0, used under MIT (THIRD-PARTY-NOTICES.md).
//
// Changes from the source:
// - The values are those of BloomEffect, Bevy's Bloom::OLD_SCHOOL where no volume sets them, read each frame, in
//   place of the Bloom component, without its scale (Magic has no anamorphic bloom). The composite mode is Additive
//   alone, and max_mip_dimension is 512.
// - The texture is R16G16B16A16Sfloat, as Magic has no Rg11b10Ufloat format.
// - The blend of an upsample is a constant and a destination factor that the shader applies, in place of a blend
//   state: Constant and One, as Additive.
// - The threshold is in the picture's light after the auto exposure, as Bevy's is in a picture that its camera's
//   exposure has already scaled: the first downsample divides it by the adapted exposure that it reads.
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.PostEffects;

/// <summary>
/// The twin of <c>BloomConstants</c> in <c>PostEffects/Bloom.slang</c>: Bevy's <c>BloomUniforms</c> for a bloom over
/// the whole picture, and the textures.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BloomConstants
{
    public uint Source;
    public uint Bloom;
    public uint Sampler;
    public Vector4 ThresholdPrecomputations;

    /// <summary>
    /// The auto exposure's buffer: one float, the view's exposure in stops.
    /// </summary>
    public uint Exposure;
}

/// <summary>
/// Bevy's bloom on the CPU: the size of its texture, its uniform, and the blend of each level.
/// </summary>
internal static class Bloom
{
    /// <summary>
    /// The height in texels of the bloom's largest level, Bevy's <c>max_mip_dimension</c>. Its width keeps the
    /// picture's shape.
    /// </summary>
    private const int MaxMipDimension = 512;

    /// <summary>
    /// The size of the bloom texture's first level for a picture of <paramref name="viewport"/>, and its levels, as
    /// Bevy's <c>prepare_bloom_textures</c> picks them.
    /// </summary>
    public static (Size Size, int Levels) GetTextureSize(Size viewport)
    {
        // How many times we can halve the resolution minus one so we don't go unnecessarily low
        int mipCount = Math.Max(BitOperations.Log2(MaxMipDimension), 2) - 1;
        float mipHeightRatio = MaxMipDimension / (float)viewport.Height;
        Size size = new(
            Math.Max((int)MathF.Round(viewport.Width * mipHeightRatio), 1),
            Math.Max((int)MathF.Round(viewport.Height * mipHeightRatio), 1)
        );

        return (size, mipCount);
    }

    /// <summary>
    /// Bevy's <c>BloomUniforms::threshold_precomputations</c>, as its <c>extract_component</c> works them out.
    /// </summary>
    public static Vector4 GetThresholdPrecomputations(in GpuBloomEffect bloom)
    {
        float threshold = bloom.Threshold;
        float knee = threshold * Math.Clamp(bloom.ThresholdSoftness, 0, 1);

        return new Vector4(threshold, threshold - knee, 2 * knee, 0.25f / (knee + 0.00001f));
    }

    /// <summary>
    /// Calculates blend intensities of blur pyramid levels during the upsampling + compositing stage: Bevy's
    /// <c>compute_blend_factor</c>. It is the factor that the level below is added by into <paramref name="mip"/>'s
    /// level above, as Bevy's blend constant for its additive composite mode.
    /// </summary>
    /// <remarks>
    /// The function assumes all pyramid levels are upsampled and blended into higher frequency ones using this function
    /// to calculate blend levels every time. The final (highest frequency) pyramid level in not blended into anything
    /// therefore this function is not applied to it. As a result, the <paramref name="mip"/> parameter of 0 indicates
    /// the second-highest frequency pyramid level (in our case that is the 0th mip of the bloom texture with the
    /// original image being the actual highest frequency level).
    /// </remarks>
    /// <param name="bloom">The bloom's values.</param>
    /// <param name="mip">
    /// The index of the lower frequency pyramid level (0 - <paramref name="maxMip"/>, where 0 indicates highest
    /// frequency mip but not the highest frequency image).
    /// </param>
    /// <param name="maxMip">The index of the lowest frequency pyramid level.</param>
    public static float ComputeBlendFactor(in GpuBloomEffect bloom, float mip, float maxMip)
    {
        float lfBoost =
            (1 - MathF.Pow(1 - (mip / maxMip), 1 / (1 - bloom.LowFrequencyBoostCurvature))) * bloom.LowFrequencyBoost;
        float highPassLq = 1 - Math.Clamp(((mip / maxMip) - bloom.HighPassFrequency) / bloom.HighPassFrequency, 0, 1);

        return (bloom.Intensity + lfBoost) * highPassLq;
    }
}
