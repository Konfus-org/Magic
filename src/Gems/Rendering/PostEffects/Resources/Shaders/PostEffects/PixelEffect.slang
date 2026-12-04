// The pass that runs one pixel effect (Effect/IPixelEffect.slang) over the picture of a view: it reads the picture
// before the effect, and writes the effect's colour mixed with it by the weight of the effect at the camera.
module "PostEffects/PixelEffect";
import Core.Heap;
import Core.Pass;
import Effect.IPixelEffect;

// The twin of PixelEffectConstants in PixelEffectConstants.cs. The pass header's x is the buffer of these rows, and its y the
// row of this pass.
public struct PixelEffectConstants
{
    // The picture before the effect.
    public TextureRef source;
    // Linear, clamped.
    public SamplerRef sampler;
    // The picture after the effect, which the pass writes.
    public uint destination;
    // The params of the effect, as the volumes at the camera blend them, and where they start in bytes.
    public BufferRef params;
    public uint paramsOffset;
    // How much of the effect holds at the camera, from 0 to 1.
    public float weight;
}

static const uint ConstantsBytes = 24u;

[shader("compute")]
[numthreads(8, 8, 1)]
public void ApplyPixelEffect<TEffect : IPixelEffect>(uint3 id : SV_DispatchThreadID)
{
    PassHeader header = GetPassHeader();
    BufferRef rows = { header.x };
    PixelEffectConstants constants = rows.Load<PixelEffectConstants>(header.y * ConstantsBytes);
    StorageRef destination = { constants.destination, 0u };
    uint2 size = destination.GetSize();
    if (any(id.xy >= size))
        return;

    PixelEffectInputs inputs;
    inputs.color = constants.source.Load(id.xy, 0u);
    inputs.uv = (float2(id.xy) + 0.5) / float2(size);
    inputs.pixel = id.xy;
    inputs.size = float2(size);
    inputs.source = constants.source;
    inputs.sampler = constants.sampler;
    TEffect effect = constants.params.Load<TEffect>(constants.paramsOffset);
    destination.Store(id.xy, lerp(inputs.color, effect.Apply(inputs), constants.weight));
}
