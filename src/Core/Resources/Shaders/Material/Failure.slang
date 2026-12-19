// A solid failure: the colour of what failed, in place of the surface. A renderer draws a mesh whose model, material
// or material shader failed with it, and flashes it.
module "Magic/Material/Failure";

import Magic.Surface.Surface;
import Magic.Material.IMaterial;

public struct FailureSurface : IMaterial
{
    public float3 color;

    public SurfaceOutputs Evaluate(SurfaceInputs inputs)
    {
        SurfaceOutputs surface;
        surface.baseColor = float3(0.0);
        surface.normal = inputs.normal;
        surface.roughness = 1.0;
        surface.metalness = 0.0;
        surface.emissive = color;
        surface.occlusion = 1.0;
        surface.alpha = 1.0;
        return surface;
    }
}
