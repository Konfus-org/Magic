# Third-party notices

The SkyLight gem contains ports of the code below. It also fills the forward renderer's module
src/Gems/Rendering/ForwardRendering/Resources/Shaders/ForwardRendering/EnvironmentMap.slang with a port of Bevy.

## Bevy

- Source: https://github.com/bevyengine/bevy, v0.20.1, commit a0577b5c6a7b208719dd761c5c6a7a539e472a97.
- Files: crates/bevy_pbr/src/light_probe/generate.rs, crates/bevy_pbr/src/light_probe/copy.wesl,
  crates/bevy_pbr/src/light_probe/environment_filter.wesl, crates/bevy_pbr/src/light_probe/environment_map.wesl,
  crates/bevy_core_pipeline/src/mip_generation/downsample.wesl, and the helpers that they import from
  crates/bevy_pbr/src/render/utils.wesl, crates/bevy_pbr/src/render/pbr_lighting.wesl and
  crates/bevy_render/src/maths.wesl.
- Ported into: Renderer.cs, Resources/Shaders/SkyLight/Copy.slang, Resources/Shaders/SkyLight/Downsample.slang,
  Resources/Shaders/SkyLight/EnvironmentFilter.slang, and ForwardRendering/EnvironmentMap.slang.
- Licence: MIT or Apache-2.0, used under MIT.

```text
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

## FidelityFX Single Pass Downsampler

- Source: https://github.com/GPUOpen-Effects/FidelityFX-FSR2, FSR 2.2, commit 1680d1ed. Bevy's downsample.wesl is
  itself a port of FidelityFX SPD.
- File: src/ffx-fsr2-api/shaders/ffx_spd.h: `SpdReduceLoadSourceImage4`, the average of four texels of the source.
- Ported into: Resources/Shaders/SkyLight/Downsample.slang.
- Licence: MIT.

```text
FidelityFX Super Resolution 2.2
=================================
Copyright (c) 2022-2023 Advanced Micro Devices, Inc. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.  IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```
