// The point effect that sets the ambiance inside a volume, or everywhere with no volume: the light that reaches every
// surface from all around, and the floor that no occlusion takes away. Outside every volume, the renderer's settings
// give both. A value that a material leaves out takes its initializer here. A ceiling of 0 gives no floor, so a
// material sets it.
module "PostProcessing/AmbianceEffect";
import Effect.IPointEffect;

public struct AmbianceEffect : IPointEffect
{
    // The colour of the ambient light and of its floor.
    public float3 color = float3(1.0);
    // The light that reaches every surface from all around, in nits, which occlusion takes away.
    public float luminance = 0.0;
    // The nits of the floor for each lux that the world's light gives the ground (GpuWorld.Illuminance), as the
    // renderer's AmbientFloorShare. 0 for a fixed floor.
    public float share = 0.0;
    // The least and the most light of the floor, in nits: the floor is share times the world's light, clamped to them.
    public float floor = 0.0;
    public float ceiling = 0.0;
}
