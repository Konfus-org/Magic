// The rule of the channels of LocalLightVisibility (SurfaceImages.cs of DeferredRendering), which the shading and a
// shadow gem share: each point, spot or rect light that casts a shadow, and whose range holds the point, takes the next
// channel, in the order of the world's lights: the points, the spots, then the rects. The lights after the first
// LOCAL_SHADOW_CHANNELS take no channel and no shadow.
module "DeferredRendering/LightVisibility";
import DeferredRendering.Lights;

// The channels of LocalLightVisibility: the shadowed point, spot and rect lights that a point can take a shadow of.
public static const uint LOCAL_SHADOW_CHANNELS = 4u;

// Whether the light takes a channel of LocalLightVisibility at the point: it casts a shadow, and the point is in its
// range.
public bool takes_shadow_channel(GpuLight light, float3 world_position)
{
    if ((light.flags & POINT_LIGHT_FLAGS_SHADOWS_ENABLED_BIT) == 0u)
        return false;

    // A rect light's row holds its height where the other rows hold 1 over the square of the range, so it takes the
    // value that rect_light of DeferredRendering/PbrLighting.slang fades its light with.
    float inverse_square_range = (light.flags & POINT_LIGHT_FLAGS_RECT_LIGHT_BIT) != 0u
        ? 1.0 / max(light.range * light.range, 0.0001)
        : light.color_inverse_square_range.w;
    float3 light_to_point = world_position - light.position_radius.xyz;
    return dot(light_to_point, light_to_point) * inverse_square_range < 1.0;
}
