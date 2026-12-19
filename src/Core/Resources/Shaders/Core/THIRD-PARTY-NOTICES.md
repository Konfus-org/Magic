# Third-party notices

Parts of the shared shader library are ports of Bevy (https://github.com/bevyengine/bevy), tag v0.20.1, commit
a0577b5c6a7b208719dd761c5c6a7a539e472a97:

- `Core/Math.slang`: `GetOrthonormalBasis` ports `orthonormalize` and `quat_rotate` ports `quat_rotate` of
  `crates/bevy_render/src/maths.wesl`, and `GetDownsampleTexel` ports `remap_for_wave_reduction` of
  `crates/bevy_core_pipeline/src/mip_generation/`.
- `Core/Noise.slang`: `interleaved_gradient_noise`, `rand_f`, `rand_vec2f` and the spiral offsets of
  `crates/bevy_pbr/src/render/utils.wesl`.
- `World/World.slang` and `Surface/MaterialSurface.slang` port the mesh and material types of `crates/bevy_pbr`
  (`render/mesh*.wesl`, `render/pbr*.wesl` and `pbr_material.rs`).
- `Graphics/Worlds/Sun.cs` of Core holds Bevy's angular size of the sun (`SUN_ANGULAR_SIZE`).
- `View/View.slang` ports `crates/bevy_render/src/view.wesl`, `crates/bevy_pbr/src/prepass/bindings.wesl` and
  `crates/bevy_pbr/src/render/view_transformations.wesl`.
- `Core/Output.slang`: the full-screen triangle ports
  `crates/bevy_core_pipeline/src/fullscreen_vertex_shader.wesl`.
- `Graphics/Views/ViewStep.cs` of Core ports the view matrices and the exposure of Bevy.

Bevy is under the MIT licence or the Apache License 2.0, at your choice. Magic uses it under the MIT licence:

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

## Godot-Octahedral-Impostors

`get_frame_basis` of `Core/Math.slang` ports the basis of `SpriteProjection` of
`addons/octahedral_impostors/materials/shaders/ImpostorShader.shader` of Godot-Octahedral-Impostors
(https://github.com/wojtekpil/Godot-Octahedral-Impostors), branch `master`. It is under the MIT licence:

```
MIT License

Copyright (c) 2020 wojtekpil, K. S. Ernest (iFire) Lee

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
