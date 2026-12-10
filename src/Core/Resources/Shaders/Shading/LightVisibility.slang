// The rule of the channels of LocalLightVisibility (SurfaceImages.cs of Core), which the shading and a shadow gem share: each point
// or spot light that casts a shadow, and whose range holds the point, takes the next channel, in the order of the
// scene's lights, points first. The lights after the first LOCAL_SHADOW_CHANNELS take no channel and no shadow.
module "Shading/LightVisibility";
import Scene.Lights;

// The channels of LocalLightVisibility: the shadowed point and spot lights that a point can take a shadow of.
public static const uint LOCAL_SHADOW_CHANNELS = 4u;

// Whether the light takes a channel of LocalLightVisibility at the point: it casts a shadow, and the point is in its range.
public bool takes_shadow_channel(ClusteredLight light, float3 world_position)
{
    if ((light.flags & POINT_LIGHT_FLAGS_SHADOWS_ENABLED_BIT) == 0u)
        return false;

    float3 light_to_point = world_position - light.position_radius.xyz;
    return dot(light_to_point, light_to_point) * light.color_inverse_square_range.w < 1.0;
}
