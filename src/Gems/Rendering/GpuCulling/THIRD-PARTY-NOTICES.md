# Third-party notices

The culling's shaders in `Resources/Shaders/GpuCulling/` (`Cull.slang`, `OcclusionCulling.slang` and `DownsampleDepth.slang`) and the order of its passes in `Renderer.cs` are a port of Bevy v0.20.1 (https://github.com/bevyengine/bevy, tag v0.20.1, commit a0577b5c6a7b208719dd761c5c6a7a539e472a97): `crates/bevy_pbr/src/render/mesh_preprocess.wesl`, `occlusion_culling.wesl`, `build_indirect_params.wesl` and `reset_indirect_batch_sets.wesl`, `crates/bevy_render/src/occlusion_culling/mesh_preprocess_types.wesl`, `crates/bevy_render/src/maths.wesl`, `crates/bevy_core_pipeline/src/mip_generation/experimental/downsample_depth.wesl` and `depth.rs`, and `crates/bevy_pbr/src/render/gpu_preprocess.rs`. Bevy is under MIT or Apache-2.0. Magic uses it under this licence:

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

Bevy bases `downsample_depth.wesl` on AMD's FidelityFX SPD v2.1 (https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK, `sdk/include/FidelityFX/gpu/spd/ffx_spd.h`). Magic ports Bevy's shader, not SPD's code.

The choice of a level of detail follows the method in the README of meshoptimizer (https://github.com/zeux/meshoptimizer, "Simplification"). Magic copies no code of it.

The receiver mask of the shadow views (`ReceiverMask.slang`, and its test in `Cull.slang`) follows the fragment mask of Bittner, Mattausch, Silvennoinen and Wimmer, "Shadow Caster Culling for Efficient Shadow Mapping", I3D 2011, section 4.4. The paper has no code, so Magic copies none.
