# Third-party notices

`Occlusion` in this folder is a port of BNAO (below). The other shading modules are ports of parts of Bevy
(https://github.com/bevyengine/bevy), v0.20.1, commit a0577b5c6a7b208719dd761c5c6a7a539e472a97:

- `Mesh` ports the vertex of `crates/bevy_pbr` (`render/mesh*.wesl` and `prepass/prepass.wesl`) and
  `crates/bevy_render/src/maths.wesl`.
- `Mesh` also ports the dithered cross-fade of visibility ranges: `get_visibility_range_dither_level` of
  `crates/bevy_pbr/src/render/mesh_functions.wesl`, and `visibility_range_dither` and `DITHER_THRESHOLD_MAP` of
  `crates/bevy_pbr/src/render/pbr_functions.wesl`. Magic's culling picks the two levels and their shares, and the
  dither level is in the high bits of the instance's slot.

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

## BNAO

`Occlusion` and `Graphics/Resources/OcclusionBaker.cs` of Core are a port of the ambient occlusion bake of BNAO
(https://github.com/Fewes/BNAO), commit `bb5dc55fd7fe456dbbb87e82af08938eedb429ce`:

- `Assets/BNAO/Editor/BNAO.cs`: `PointsOnSphere`, and the camera of each sample direction.
- `Assets/BNAO/Shaders/BNAO.shader`: the shadow compare with its normal offset, the half sphere and the mean of the
  visibility (`MODE_AO`).
- `Assets/BNAO/Shaders/BNAO_PostProcess.shader`: the division by the AO bias.

`Occlusion.slang` lists the changes from the source. It is under the MIT licence:

```
MIT License

Copyright (c) 2019 Felix Westin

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
