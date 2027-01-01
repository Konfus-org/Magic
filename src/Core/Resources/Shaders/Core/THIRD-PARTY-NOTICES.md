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
- `Graphics/Rendering.cs` of Core ports the view matrices and the exposure of Bevy.

Bevy is under the MIT license or the Apache License 2.0, at your choice. Magic uses it under the MIT license:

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

`GetFrameBasis` of `Core/Math.slang` ports the basis of `SpriteProjection` of
`addons/octahedral_impostors/materials/shaders/ImpostorShader.shader` of Godot-Octahedral-Impostors
(https://github.com/wojtekpil/Godot-Octahedral-Impostors), commit 2275417fb7de9353de321f0256713fdb5e9bb96d, the
last commit that changes the file. It is under the MIT license:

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

## meshoptimizer

The vertex that the vertex pool holds (`GpuVertex.cs` in Core's `Graphics/Gpu`, and its unpacking in
`World/World.slang`) is quantized as meshoptimizer does it (https://github.com/zeux/meshoptimizer, tag `v1.3`, commit
9e1f07b159d3cb777f1c67ed31fc11fd117986f4): `meshopt_encodeFilterOct` in `src/vertexfilter.cpp` with 16 bits for the
normal and the tangent, `decodeFilterOct` in the same file for the decode, and `meshopt_quantizeSnorm` in
`src/quantization.cpp` for the occlusion. The position is not from meshoptimizer: it is on a grid of Magic's own
(`PositionPacking.cs`). meshoptimizer is under this license:

```
MIT License

Copyright (c) 2016-2026 Arseny Kapoulkine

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

Changes from the source: the code is ported to C# and Slang, not copied. A normal or a tangent of no length is the pair
0x80008000, which no vector encodes to. The position is 16 bits in the bounds of its mesh, and the sign of the tangent
and the occlusion share 16 bits.
