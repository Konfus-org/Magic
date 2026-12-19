// The pixel effect contract: an effect that changes the picture of a view, pixel by pixel, such as a tint. A module
// implements it in a struct named for its file, whose fields are the effect's params by name: numbers alone. A .mat
// names the module and sets the params, and a PostProcessing component names the .mat. Beside a Volume, the effect
// fades in as the camera goes into the volume: the renderer blends the params of the volumes that the camera is in,
// and mixes the effect's colour with the picture's by the weight. The post effects gem runs each effect in a pass of
// its own, on the HDR picture, before the bloom and the tonemap.
module "PostProcessing/Effect/IPixelEffect";

import Magic.Core.Heap;

// What an effect gets for one pixel.
public struct PixelEffectInputs
{
    // The colour of the pixel before the effect: linear HDR, with the camera's exposure.
    public float4 color;
    // The place of the pixel's centre in the picture, from 0 to 1, with y down.
    public float2 uv;
    public uint2 pixel;
    // The size of the picture in pixels.
    public float2 size;
    // The picture before the effect, to read other pixels of, and a linear, clamped sampler for it.
    public TextureRef source;
    public SamplerRef sampler;
}

// The contract is IDefaultInitializable, so that the renderer can make the struct with its initializers: a param that
// a .mat leaves out takes the initializer of its field, or 0 with none.
public interface IPixelEffect : IDefaultInitializable
{
    // The colour of the pixel after the effect, at its full weight.
    float4 Apply(PixelEffectInputs inputs);
}
