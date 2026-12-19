// The copy that the Bridge gem reads back: the picture of a view, encoded for the owner of Magic.
module "Bridge/Bridge";
import Core.Heap;
import Core.Output;
import Core.Pass;

// The twin of BridgeConstants in BridgeConstants.cs.
public struct BridgeConstants
{
    // The picture for the display, or the picture in HDR when no gem made one.
    public TextureRef source;
    public SamplerRef sampler;
    public uint pad0;
    public uint pad1;
}

// The picture, opaque. The R8G8B8A8Srgb target encodes the linear colour and clamps it.
[shader("pixel")]
public float4 EncodeBridgePixel(FullscreenVaryings in) : SV_Target0
{
    BridgeConstants constants = LoadConstants<BridgeConstants>();
    float4 source = constants.source.SampleLevel(constants.sampler, in.uv, 0.0);
    return float4(source.rgb, 1.0);
}
