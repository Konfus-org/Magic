// The point effect that sets the ambient light inside a volume: the light that reaches every surface from all around,
// and the floor that no occlusion takes away. Outside every volume, the renderer's settings give both.
module "ForwardRendering/AmbientEffect";
import Effect.IPointEffect;

public struct AmbientEffect : IPointEffect
{
    // The colour of the ambient light and of its floor.
    public float3 color = float3(1.0);
    // The light that reaches every surface from all around, in nits, which occlusion takes away.
    public float luminance = 0.0;
    // The least light that reaches every surface from all around, in nits, which no occlusion takes away. The frame's
    // floor stays where it is larger.
    public float floor = 0.0;
}
