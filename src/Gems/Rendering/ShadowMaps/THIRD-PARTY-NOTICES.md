# Third-party notices

The C# port in `LightViews.cs`, the shader `Resources/Shaders/ShadowMaps/SetupCascades.slang`, and the shader `Resources/Shaders/ShadowMaps/Shadows.slang` are ports of parts of Bevy (https://github.com/bevyengine/bevy), v0.20.1, commit a0577b5c6a7b208719dd761c5c6a7a539e472a97: `crates/bevy_light/src/cascade.rs`, `crates/bevy_light/src/spot_light.rs`, `crates/bevy_camera/src/primitives.rs`, `crates/bevy_camera/src/projection.rs`, `crates/bevy_pbr/src/render/light.rs`, `crates/bevy_pbr/src/render/shadows.wesl`, `crates/bevy_pbr/src/render/shadow_sampling.wesl`, `crates/bevy_pbr/src/render/pbr_lighting.wesl`, `crates/bevy_pbr/src/render/utils.wesl` and `crates/bevy_render/src/maths.wesl`. Bevy is under the MIT licence or the Apache License 2.0, at your choice. This gem uses it under the MIT licence:

```
MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Godot

The sun's soft shadow in `ShadowMaps/Shadows.slang` (`sample_directional_soft_shadow`, its call and its sample
disc), and the caster reach of the cascades' near planes in
`Resources/Shaders/ShadowMaps/SetupCascades.slang`, are ports of parts of Godot Engine
(https://github.com/godotengine/godot), 4.5-stable, commit 876b290332ec6f2e6d173d08162a02aa7e6ca46d:
`servers/rendering/renderer_rd/shaders/scene_forward_lights_inc.glsl`,
`servers/rendering/renderer_rd/shaders/forward_clustered/scene_forward_clustered.glsl`,
`servers/rendering/renderer_rd/renderer_scene_render_rd.cpp`, `servers/rendering/renderer_rd/storage_rd/light_storage.cpp`
and `servers/rendering/renderer_scene_cull.cpp`. It is under the MIT licence:

```
Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md).
Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### Kept maps of point and spot lights (design only)

The renderer draws the map of a point or spot light again only when the light or a caster in it changed. The
design is Godot's: `RendererSceneCull::_instance_pair` in `servers/rendering/renderer_scene_cull.cpp`, commit
dbd0f4c2f2a1b7d4ec873b7f4284b3dcbf26a449, calls `light->make_shadow_dirty()` for a geometry instance that casts
shadows, and a light that is not dirty keeps its shadow. No code is copied: the test here is the world's box of what
moved against the light's range.

## The far caster maps (Magic's own)

The second map of each of the sun's first two cascades, and the product of the two filters
(`sample_directional_cascade` in `ShadowMaps/Shadows.slang`, `write_cascade` in
`Resources/Shaders/ShadowMaps/SetupCascades.slang`), have no source. Each map takes Godot's
`sample_directional_soft_shadow` above, with one change: a texel is a blocker when its depth is above a depth that the
caller gives, which is the receiver's depth for a cascade's map and the depth of the split plane for a far caster
map.

## The shadow of a rect light (Magic's own)

Bevy's rect light casts no shadow, so no source is ported for the shadow of a rect light. The renderer casts it from
the centre of the rectangle, with the cube maps and the soft shadow of a point light above. The size of that soft
shadow is the radius of a disc with the area of the rectangle.

## MJP's Shadows

The depth reduction in `Resources/Shaders/ShadowMaps/DepthBounds.slang`, and the fit of the cascades on the GPU with its
logarithmic split in `Resources/Shaders/ShadowMaps/SetupCascades.slang`, are ports of `Shadows/DepthReduction.hlsl` and
`Shadows/SetupShadows.hlsl` of MJP's
Shadows sample (https://github.com/TheRealMJP/Shadows), which implements the cascade fit of Sample Distribution Shadow
Maps (Lauritzen, Salvi and Lefohn, I3D 2011). The depth that each sample of a point light's soft shadow compares with,
`get_receiver_plane_depth` in `ShadowMaps/Shadows.slang`, is an adaptation of
`ComputeReceiverPlaneDepthBias` in `Shadows/Mesh.hlsl` of the same sample to the directions of a cube. The sample is
under the MIT licence:

```
The MIT License (MIT)

Copyright (c) 2016 MJP

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Bevy's contact shadows

`Resources/Shaders/ShadowMaps/ContactShadows.slang` and the constants of the contact shadows in `SurfaceShadows.cs`
port `calculate_contact_shadow` of Bevy's `crates/bevy_pbr/src/render/pbr_functions.wesl` and the settings of
`crates/bevy_pbr/src/contact_shadows.rs`, Bevy v0.20.1, under the MIT licence above.
