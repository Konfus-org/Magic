# Third-party notices

The shaders in `Resources/` (`Prepass`, `Lighting` and `Transparency`) and the passes of the prepass, the transparency and the deferred lighting (`Prepass.cs`, `Transparency.cs`, `Lighting.cs`), and the light clusters (`Clusters.cs`, from `crates/bevy_light/src/cluster/assign.rs` and `cluster/mod.rs`), are ports of parts of Bevy (https://github.com/bevyengine/bevy), v0.20.1: `crates/bevy_pbr` (`deferred/deferred_lighting.wesl`, `deferred/functions.wesl`, `render/pbr.wesl`, `render/pbr_fragment.wesl`, `render/pbr_prepass.wesl`, `render/clustered_forward.wesl`, `prepass/` and `material.rs`) and Bevy's order-independent transparency (`crates/bevy_core_pipeline/src/oit`). The table of the rect lights, `Resources/Luts/ltc.ktx2`, is Bevy's `crates/bevy_pbr/src/ltc/ltc.ktx2` with its supercompression taken off, and `AreaLightLuts.cs`, `AreaLightTable.cs` and `Importer.cs` hold it as the `AreaLightLuts` of `crates/bevy_pbr/src/lib.rs` does. The section "The shading modules" below names the sources of the modules that they import. Bevy is under the MIT licence or the Apache License 2.0, at your choice. This gem uses it under the MIT licence:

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

## The shading modules

The other modules in `Resources/` are ports of parts of Bevy v0.20.1, under the MIT licence
above:

- `PbrLighting`, `PbrFunctions`, `DiffuseTransmission`, `ReflectionProbes`, `Transmission`, `Shading`, `Depth`, `GBuffer` and `Layers` port `crates/bevy_pbr`
  (`render/pbr*.wesl`, `deferred/functions.wesl`, `render/mesh*.wesl`, `prepass/`, `transmission/` and
  `pbr_material.rs`) and `crates/bevy_render/src/maths.wesl`. `PbrFunctions` also holds
  `compute_cubemap_sample_dir` of `light_probe/environment_map.wesl`, the parallax correction of a reflection probe,
  and the weight of a probe at a point from `light_probe_iterator_next` of `crates/bevy_pbr/src/light_probe.wesl`
  (`get_probe_weight`): 1 inside the probe's box, with a ramp to 0 at its faces over the falloff.
- `get_probe_specular` of `ReflectionProbes` moves the direction of the read of a probe's cube from the box towards the
  reflection by the roughness. It is one line of Listing F.2, "Box local light probe evaluation code", of Lagarde and
  de Rousiers, "Moving Frostbite to Physically Based Rendering 3.0", SIGGRAPH 2014 course notes, version 3.2
  (https://seblagarde.wordpress.com/wp-content/uploads/2015/07/course_notes_moving_frostbite_to_pbr_v32.pdf):
  `localR = lerp(localR, MainR, linearRoughness)`. The notes are a publication with no licence of their own; the line
  is a formula of the method. The distance based roughness of the same listing is not taken.
- `PbrLighting` holds the rect lights of `render/pbr_lighting.wesl` (`ltc_integrate_edge`, `ltc_integrate_quad`,
  `unpack_clustered_rect_light` and `rect_light`), which follow "Real-Time Polygonal-Light Shading with Linearly
  Transformed Cosines" (Eric Heitz, Jonathan Dupuy, Stephen Hill and David Neubelt, ACM Transactions on Graphics,
  Proceedings of ACM SIGGRAPH 2016, 35(4)). The notice of the table that they read is below. Bevy's rect light has no shadow. The shadow that `PbrFunctions` and `LightVisibility` give a rect light is
  Magic's own and not a port.
- `Lights` ports `crates/bevy_pbr/src/render/mesh_view_types.wesl` and the cluster lookup of
  `crates/bevy_pbr/src/render/clustered_forward.wesl`. `LightRows.cs` ports the light rows of
  `crates/bevy_pbr/src/render/light.rs` (`prepare_lights`, and the size and the luminance of a rect light of
  `extract_lights`).
- `EnvironmentLight` ports `crates/bevy_pbr/src/light_probe/environment_map.wesl` and the helpers of
  `crates/bevy_pbr/src/render/utils.wesl`.
- `ShadowSampling` ports the filters of a 2D shadow map of `crates/bevy_pbr/src/render/shadow_sampling.wesl`: the
  2x2 comparison, Castano '13, Jimenez '14 and the blocker search of PCSS.
- `Occlusion` ports `crates/bevy_pbr/src/ssao/utils.wesl` (`ssao_multibounce`) and the
  `SCREEN_SPACE_AMBIENT_OCCLUSION` branch of `pbr_input_from_standard_material` in
  `crates/bevy_pbr/src/render/pbr_fragment.wesl`.

## XeGTAO

The normal of a surface from the depths around its pixel, in `DepthNormal.slang`, is a port of
`XeGTAO_CalculateEdges`, `XeGTAO_CalculateNormal` and `XeGTAO_ComputeViewspaceNormal` of Intel XeGTAO
(https://github.com/GameTechDev/XeGTAO), `Source/Rendering/Shaders/XeGTAO.hlsli`, commit
a5b1686c7ea37788eeb3576b5be47f7c03db532c. The read of the sky's diffuse light along the bent normal ports XeGTAO's
sample, at the same commit (the Filament file below). XeGTAO is Copyright (C)
2016-2021 Intel Corporation, under the MIT licence, whose text is above.

## Filament

These are ports of Google's Filament (https://github.com/google/filament), branch main:

- The geometric specular anti-aliasing in `SpecularAntiAliasing.slang` (`computeKernelRoughness` and
  `normalFiltering`) ports `shaders/src/surface_lighting.fs`, with the default variance and threshold of
  `libs/filamat/include/filamat/MaterialBuilder.h`, and the derivatives scale of `FRenderer::prepareUpscaler` in
  `filament/src/details/Renderer.cpp` (commit 3cd45c52).
- The shading takes no specular occlusion from the ambient occlusion (`Occlusion.slang`), as
  `SpecularAmbientOcclusion::NONE` of `libs/filamat/include/filamat/MaterialBuilder.h`: the value that a material
  starts with, and the default on mobile.
- The read of the sky's diffuse light along `normalize(N + bent normal)` in `PbrFunctions.slang` ports XeGTAO's
  `Source/Rendering/Shaders/Filament/light_indirect.va.fs`, which XeGTAO's `Filament/info.txt` says uses parts of
  Filament.
- The weights of `HalfSize.slang` port the high quality branch of `evaluateSSAO` in
  `shaders/src/surface_ambient_occlusion.fs`.

Filament is under the Apache License 2.0:

```
                                 Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS

   APPENDIX: How to apply the Apache License to your work.

      To apply the Apache License to your work, attach the following
      boilerplate notice, with the fields enclosed by brackets "[]"
      replaced with your own identifying information. (Don't include
      the brackets!)  The text should be enclosed in the appropriate
      comment syntax for the file format. We also recommend that a
      file or class name and description of purpose be included on the
      same "printed page" as the copyright notice for easier
      identification within third-party archives.

   Copyright 2023 The Android Open Source Project

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.
```

## The table of the rect lights

Bevy's `crates/bevy_pbr/src/lib.rs` names the source of `ltc.ktx2`: "LUT source and fitting code",
https://github.com/selfshadow/ltc_code/blob/master/fit/results. Bevy ships the file in its crate, under its licence
above, and states no other licence for it. The table holds the fit of the paper "Real-Time Polygonal-Light Shading with
Linearly Transformed Cosines" (Eric Heitz, Jonathan Dupuy, Stephen Hill and David Neubelt, ACM Transactions on
Graphics, Proceedings of ACM SIGGRAPH 2016, 35(4)). The `LICENSE` file of `selfshadow/ltc_code` is this:

```
Copyright (c) 2017, Eric Heitz, Jonathan Dupuy, Stephen Hill and David Neubelt.
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

* If you use (or adapt) the source code in your own work, please include a
  reference to the paper:

  Real-Time Polygonal-Light Shading with Linearly Transformed Cosines.
  Eric Heitz, Jonathan Dupuy, Stephen Hill and David Neubelt.
  ACM Transactions on Graphics (Proceedings of ACM SIGGRAPH 2016) 35(4), 2016.
  Project page: https://eheitzresearch.wordpress.com/415-2/

* Redistributions of source code must retain the above copyright notice, this
  list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice,
  this list of conditions and the following disclaimer in the documentation
  and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Bevy's environment filter

- Source: https://github.com/bevyengine/bevy, v0.20.1, commit a0577b5c6a7b208719dd761c5c6a7a539e472a97.
- Files: crates/bevy_pbr/src/light_probe/generate.rs, crates/bevy_pbr/src/light_probe/environment_filter.wesl,
  crates/bevy_pbr/src/light_probe/environment_map.wesl, crates/bevy_core_pipeline/src/mip_generation/downsample.wesl,
  and the helpers that they import from crates/bevy_pbr/src/render/utils.wesl,
  crates/bevy_pbr/src/render/pbr_lighting.wesl and crates/bevy_render/src/maths.wesl.
- Ported into: EnvironmentFilter.cs, Resources/CubeFaces.slang,
  Resources/Downsample.slang and Resources/EnvironmentFilter.slang.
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
- Ported into: Resources/Downsample.slang.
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

## The culling

The culling's shaders in `Resources/Culling/` (`Cull.slang`, `OcclusionCulling.slang` and `DownsampleDepth.slang`) and the order of its passes in `Culling/Renderer.cs` are a port of Bevy v0.20.1 (https://github.com/bevyengine/bevy, tag v0.20.1, commit a0577b5c6a7b208719dd761c5c6a7a539e472a97): `crates/bevy_pbr/src/render/mesh_preprocess.wesl`, `occlusion_culling.wesl`, `build_indirect_params.wesl` and `reset_indirect_batch_sets.wesl`, `crates/bevy_render/src/occlusion_culling/mesh_preprocess_types.wesl`, `crates/bevy_render/src/maths.wesl`, `crates/bevy_core_pipeline/src/mip_generation/experimental/downsample_depth.wesl` and `depth.rs`, and `crates/bevy_pbr/src/render/gpu_preprocess.rs`. Magic uses it under the MIT licence at the top of this file.

Bevy bases `downsample_depth.wesl` on AMD's FidelityFX SPD v2.1 (https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK, `sdk/include/FidelityFX/gpu/spd/ffx_spd.h`). Magic ports Bevy's shader, not SPD's code.

The choice of a level of detail follows the method in the README of meshoptimizer (https://github.com/zeux/meshoptimizer, "Simplification"). Magic copies no code of it.

The receiver mask of the shadow views (`ReceiverMask.slang`, and its test in `Cull.slang`) follows the fragment mask of Bittner, Mattausch, Silvennoinen and Wimmer, "Shadow Caster Culling for Efficient Shadow Mapping", I3D 2011, section 4.4. The paper has no code, so Magic copies none.
