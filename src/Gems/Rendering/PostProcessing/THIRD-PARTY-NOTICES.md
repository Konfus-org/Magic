# Third-party notices

## Bevy

These files are ports of Bevy v0.20.1 (https://github.com/bevyengine/bevy, tag commit
a0577b5c6a7b208719dd761c5c6a7a539e472a97). Bevy is under MIT or Apache-2.0. Magic uses it under MIT.

| File | Source |
| --- | --- |
| `Resources/Shaders/PostProcessing/AutoExposure.slang` | `crates/bevy_post_process/src/auto_exposure/auto_exposure.wesl` |
| `AutoExposure.cs`, `Constants.cs` | `crates/bevy_post_process/src/auto_exposure/settings.rs`, `buffers.rs`, `compensation_curve.rs` |
| `Resources/Shaders/PostProcessing/Bloom.slang` | `crates/bevy_post_process/src/bloom/bloom.wesl` |
| `Bloom.cs`, `Constants.cs` | `crates/bevy_post_process/src/bloom/mod.rs`, `settings.rs`, `upsampling_pipeline.rs` |
| `Resources/Shaders/PostProcessing/Tonemapping.slang` | `crates/bevy_core_pipeline/src/tonemapping.wesl`, `tonemapping/tonemapping_frag.wesl`, `crates/bevy_render/src/maths.wesl` |
| `Resources/Luts/AgX-default_contrast.ktx2` | `crates/bevy_core_pipeline/src/tonemapping/luts/AgX-default_contrast.ktx2`, with its supercompression taken off |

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

## The AgX LUT

Bevy made `AgX-default_contrast.ktx2` from `obs/obs-script/AgX-default_contrast.lut.png` of AgXc by Liam Collod
(https://github.com/MrLixm/AgXc, commit 898198e0490b0551ed81412a0c22e0b72fffb7cd), a form of Troy Sobotka's AgX
(https://github.com/sobotka/AgX). Bevy's `luts/info.txt` tells how. Bevy ships the file in its crate, under its
licence above. AgXc and sobotka/AgX have no licence file at that commit, so the licence of the LUT's data upstream is
not stated.
