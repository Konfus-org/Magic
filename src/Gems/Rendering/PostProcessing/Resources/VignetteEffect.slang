// The pixel effect that darkens the picture towards its corners, as a lens does: the natural vignetting of the cos^4
// law, where the light at an angle a from the lens's axis is cos(a)^4 of the light on the axis.
// Source: Wikipedia, "Vignetting", section "Natural vignetting" (https://en.wikipedia.org/wiki/Vignetting).
module "PostProcessing/VignetteEffect";
import PostProcessing.Effect.IPixelEffect;

public struct VignetteEffect : IPixelEffect
{
    // The tangent of the angle from the lens's axis to the middle of the picture's left and right edges. 0 changes
    // nothing, and a higher value darkens the corners more.
    public float strength = 0.5;

    public float4 Apply(PixelEffectInputs inputs)
    {
        // The tangent of the pixel's angle from the axis: tan(a)^2 + 1 is 1 / cos(a)^2.
        float2 offset = (inputs.uv * 2.0 - 1.0) * float2(1.0, inputs.size.y / inputs.size.x) * strength;
        float cosSquared = 1.0 / (1.0 + dot(offset, offset));
        return float4(inputs.color.rgb * cosSquared * cosSquared, inputs.color.a);
    }
}
