// The pixel effect that tints the picture: each pixel's color times a color.
module "PostProcessing/TintEffect";
import PostProcessing.Effect.IPixelEffect;

public struct TintEffect : IPixelEffect
{
    // The color that each pixel's color is multiplied by. White changes nothing.
    public float3 color = float3(1.0);

    public float4 Apply(PixelEffectInputs inputs)
    {
        return float4(inputs.color.rgb * color, inputs.color.a);
    }
}
