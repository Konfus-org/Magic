# Third-party notices

The C# port in `LightViews.cs` and the shader `Resources/Shaders/ShadowMaps/Shadows.slang` are ports of parts of Bevy (https://github.com/bevyengine/bevy), v0.20.1, commit a0577b5c6a7b208719dd761c5c6a7a539e472a97: `crates/bevy_light/src/spot_light.rs`, `crates/bevy_pbr/src/render/light.rs`, `crates/bevy_pbr/src/render/shadows.wesl`, `crates/bevy_pbr/src/render/shadow_sampling.wesl`, `crates/bevy_pbr/src/render/pbr_lighting.wesl`, `crates/bevy_pbr/src/render/utils.wesl` and `crates/bevy_render/src/maths.wesl`. Bevy is under the MIT licence or the Apache License 2.0, at your choice. This gem uses it under the MIT licence:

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

## Godot: kept maps of point and spot lights (design only)

The renderer draws the map of a point or spot light again only when the light or a caster in it changed. The
design is Godot's: `RendererSceneCull::_instance_pair` in `servers/rendering/renderer_scene_cull.cpp`, commit
dbd0f4c2f2a1b7d4ec873b7f4284b3dcbf26a449, calls `light->make_shadow_dirty()` for a geometry instance that casts
shadows, and a light that is not dirty keeps its shadow. No code is copied: the test here is the world's box of what
moved against the light's range.

## The shadow of a rect light (Magic's own)

Bevy's rect light casts no shadow, so no source is ported for the shadow of a rect light. The renderer casts it from
the centre of the rectangle, with the cube maps and the soft shadow of a point light above. The size of that soft
shadow is the radius of a disc with the area of the rectangle.

## MJP's Shadows

The depth that each sample of a point light's soft shadow compares with, `get_receiver_plane_depth` in
`ShadowMaps/Shadows.slang`, is an adaptation of `ComputeReceiverPlaneDepthBias` in `Shadows/Mesh.hlsl` of MJP's
Shadows sample (https://github.com/TheRealMJP/Shadows), commit a83ce99377c7b46f2faecfbd7769726004f4db81, to the directions of a cube. The sample is under the MIT
licence:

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
