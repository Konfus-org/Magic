// The pixel effect that tints the picture: each pixel's colour times a colour.
module "PostProcessing/TintEffect";
import PostProcessing.Effect.IPixelEffect;

public struct TintEffect : IPixelEffect
{
    // The colour that each pixel's colour is multiplied by. White changes nothing.
    public float3 color = float3(1.0);

    public float4 Apply(PixelEffectInputs inputs)
    {
        return float4(inputs.color.rgb * color, inputs.color.a);
    }
}
