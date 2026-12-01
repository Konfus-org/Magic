# Third-party notices

The temporal anti-aliasing resolve, `Resources/Shaders/TemporalAntiAliasing/Taa.slang`, and the jitter sequence in
`Renderer.cs` are ports of Bevy v0.20.1 (https://github.com/bevyengine/bevy, tag commit
a0577b5c6a7b208719dd761c5c6a7a539e472a97), `crates/bevy_anti_alias/src/taa/taa.wesl` and
`crates/bevy_anti_alias/src/taa/mod.rs`. Bevy is under MIT or Apache-2.0. This gem uses it under MIT:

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

Bevy's `taa.wesl` takes the functions `RGB_to_YCoCg`, `YCoCg_to_RGB` and `clip_towards_aabb_center` from Playdead's
temporal reprojection (https://github.com/playdeadgames/temporal, `Assets/Shaders/TemporalReprojection.shader`), which
Bevy's source names as MIT-licensed.
