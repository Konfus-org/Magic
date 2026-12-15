# Third-party notices

The ScreenSpaceReflections gem contains ports of the code below.

## Bevy

- Source: https://github.com/bevyengine/bevy, v0.20.1, commit a0577b5c6a7b208719dd761c5c6a7a539e472a97.
- Files: crates/bevy_pbr/src/ssr.wesl, crates/bevy_pbr/src/ssr/raymarch.wesl, crates/bevy_pbr/src/ssr/mod.rs
  (`ScreenSpaceReflections`, `ScreenSpaceReflectionsUniform`), the `use_ssr` test of `apply_pbr_lighting` in
  crates/bevy_pbr/src/render/pbr_functions.wesl, `deferred_gbuffer_from_pbr_input` and
  `pbr_input_from_deferred_gbuffer` of crates/bevy_pbr/src/deferred/functions.wesl, `rand_f` and `rand_vec2f` of
  crates/bevy_pbr/src/render/utils.wesl, `sample_visible_ggx` of crates/bevy_pbr/src/render/pbr_lighting.wesl and
  `orthonormalize` of crates/bevy_render/src/maths.wesl.
- Ported into: `Resources/Shaders/ScreenSpaceReflections/Ssr.slang` (with `use_ssr` and
  `ScreenSpaceReflectionsUniform`), `ScreenSpaceReflectionsSettings.cs`, `Renderer.cs`, and Core's
  `DeferredRendering/Raymarch.slang`, which the contact shadows share, and Core's `DeferredRendering/GBuffer.slang` (the G-buffer
  fields). `rand_f` and `rand_vec2f` are `GetRandomFloat` and `GetRandomFloat2` in Core's `Core/Noise.slang`,
  `sample_visible_ggx` is in Core's `DeferredRendering/PbrLighting.slang`, and `orthonormalize` is `GetOrthonormalBasis` in
  Core's `Core/Math.slang`.
- Licence: MIT or Apache-2.0, used under MIT.

`raymarch.wesl` is Bevy's port of Tomasz Stachowiak's `raymarch.hlsl`
(https://gist.github.com/h3r2tic/9c8356bdaefbe80b1a22ae0aaee192db), Copyright (c) 2023 Tomasz Stachowiak, dual
licensed under the Apache License 2.0 or MIT, used under MIT.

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
