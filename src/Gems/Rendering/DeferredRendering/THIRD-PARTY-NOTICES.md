# Third-party notices

The shaders in `Resources/Shaders/DeferredRendering/` (`Prepass`, `Lighting` and `Transparency`) and the passes of the prepass, the transparency and the deferred lighting (`Prepass.cs`, `Transparency.cs`, `Lighting.cs`), and the light clusters (`Clusters.cs`, from `crates/bevy_light/src/cluster/assign.rs`), are ports of parts of Bevy (https://github.com/bevyengine/bevy), v0.20.1: `crates/bevy_pbr` (`deferred/deferred_lighting.wesl`, `render/clustered_forward.wesl`, `prepass/`, `cluster/assign.rs` and `material.rs`) and Bevy's order-independent transparency. The shading modules that they import are in Core (`src/Core/Resources/Shaders/Shading/`), with their own notices. Bevy is under the MIT licence or the Apache License 2.0, at your choice. This gem uses it under the MIT licence:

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
