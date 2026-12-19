# Third-party notices

The shaders in `Resources/Shaders/Impostors/` (`Octahedral`, `Bake` and `Draw`) and the bake in `Renderer.cs` are ports of
Godot-Octahedral-Impostors (https://github.com/wojtekpil/Godot-Octahedral-Impostors), branch `master`, commit
6e3bb2c6f8ff67c91ae68d56da30334bd48be7e4:

- `addons/octahedral_impostors/materials/shaders/ImpostorShader.shader`: the octahedral grid, `FrameXYToRay`,
  `SpriteProjection`, `vertex()`, `blendedColor()` and `fragment()`.
- `addons/octahedral_impostors/scripts/impostor_baker.gd`: the camera of each view, the atlases and their grid.
- `addons/octahedral_impostors/materials/normal_baker.material`: the shader that writes the normal.
- `addons/octahedral_impostors/ImpostorBaker.tscn`: the depth post process and the bake's environment.

It is under the MIT licence:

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

## Where the port differs from the source in the normals

The bake writes the normal in the space of the view's camera, and the draw reads it in another basis. So the port
decodes the normal in the basis that the bake wrote it in:

- `normal_baker.material` writes `ALBEDO = NORMAL * vec3(-1.0,1.0,-1.0) * 0.5 + 0.5;`. Godot's `NORMAL` in a fragment
  is in the camera's view space. `impostor_baker.gd` lines 133 and 135 turn the camera to the pivot with
  `look_at_from_position(position, Vector3.ZERO, Vector3.UP)`.
- `ImpostorShader.shader` lines 194 and 195 set `TANGENT = cross(NORMAL,vec3(0,0,-1));` and
  `BINORMAL = cross(TANGENT, NORMAL);`, and line 240 reads the blended normal as `NORMALMAP` in that basis.
- For a view from +X, with up +Y, the camera's right is -Z and its up is +Y. The quad's `TANGENT` is +Y and its
  `BINORMAL` is -Z. So the baked right goes to +Y, and the decoded normal is turned 90 degrees from the baked one. From
  a view along Z, `TANGENT` is zero.
- The port writes the normal with the same encoding in each view's own basis (`get_frame_basis`), and decodes the
  picked view's normal in its own basis, in the mesh's space.

A test of the two decodes, at the `cabin-trees` pose with `FrameTexels` 256 and the renderer's normal view, on the
pixels where the two decodes differ by more than 2 degrees: the median angle to the mesh's own normal is 48.9 degrees
with the source's decode and 39.8 with the port's on the aspen, and 47.4 and 39.8 on the firs behind the cabin. Both are
far from the mesh's normal on needles and leaves, which the atlas cannot hold at a pixel's size.

## Other changes from the source

- The depth in the atlas's alpha spans the whole bounds' sphere, 0 at its far side and 1 at its near side. The
  plugin's depth post process spends a quarter of the steps of the channel on it (`Bake.slang`, `Draw.slang`).
- The albedo atlas holds the colour at gamma 2.2, as Magic's G-buffer does, and the mip pass averages it as light. The
  plugin stores it linear (`Bake.slang`, `Mips.slang`, `Draw.slang`).
- The bake draws each view with the view's basis mapped to the atlas, which mirrors the mesh as Magic's cameras draw
  it, so the bake takes a fragment's front face as its back face (`Bake.slang`).
- Each pixel moves along the view to the depth that the atlas holds and writes that depth, as the pixel depth offset of
  Ryan Brucks' octahedral impostors does (shaderbits.com, 2018, which the plugin's README names). Without it, the flat
  quad in a map of the sun shadows the half of the camera's quad behind the pivot.
- The view's basis has a case for a view from straight above, as the source's has for one from straight below.
- The grid is always over the whole sphere: the source with `isFullSphere` on, through its `VecToSphereOct` and
  `OctaSphereEnc`. The source's grid over the upper half drops the sign of y, so a camera below the pivot gets the
  view from as far above: from under a tree, the lit tops of the branches in place of their shaded undersides.
- The atlases have mip levels, and the draw picks one with the level of detail of the Vulkan specification ("Scale
  Factor and Level-of-Detail") in the texels of one view, where the plugin reads level 0
  (`textureLod(atlasTexture, uv_quad_a, 0.0f)`). The levels of each view stop at its border, after NVIDIA, "Improve
  Batching Using Texture Atlases", WP-01387-001-v01. Magic: the levels stop at 4 texels on a view's side.
- `vertex()` and `blendedColor()` pick and blend the three views nearest the camera. Here each impostor shows one view,
  next to the horizon, turned to the camera with the quad: a move of the camera switched the views, and a strafe made
  each far tree snap. `quadBlendWieghts` is left out.
- `fragment()` moves the uv by the depth times `depth_scale`, 0.05, a parallax that reads six more texels for a shift
  of a few texels. The port leaves it out.
- A texel at a silhouette mixes with the empty texels around it in the levels, and its edge goes dark. Here each atlas
  holds its values times the coverage, and the draw divides them by the coverage (`Draw.slang`, `Mips.slang`).
- `fragment()` cuts out where `pow(alpha, alpha_clamp)` is under `alpha_clamp`, a coverage under 0.25. Here the cut is
  at a coverage of `alpha_clamp`, 0.5, as a masked material's alpha cutoff cuts its filtered alpha. With the values
  weighted by coverage, a texel that a thin branch covers a quarter of would show the branch at full colour.

## Block compression

`Resources/Shaders/Impostors/Compress.slang` and `BcTables.slang` are a port of Betsy (https://github.com/darksylinc/betsy), commit
cc723dcae9a6783ae572f64d12a90d60ef8d631a, by Matias N. Goldberg:

- `bin/Data/bc1.glsl`: the BC1 colour block encoder, which is stb_dxt.h by Sean Barrett (public domain or MIT) in a compute shader.
- `bin/Data/bc4.glsl`: the BC4 block of one channel.
- `src/betsy/BC1_tables.inl`: the tables of the endpoints of a flat colour.

Changes from the source: a thread encodes a whole block, where the source gives 4 threads to a BC4 block; the BC1 dither
and the STB_DXT rounding bias are left out; a block takes 2 refinements; the blocks go to a buffer at the byte offset
of the pass header, and `Renderer.cs` copies them into the levels of the compressed atlases; BC3 is a BC4 block of the
alpha and a BC1 block of the colour, and BC5 is two BC4 blocks. The depth, the normal and the occlusion atlases changed
layout: the normal holds x and y, and the draw rebuilds z; the depth is its own BC4 atlas.

It is under the MIT licence:

```
Copyright 2020-2022 Matias N. Goldberg

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.


This software uses code from:

* [GPURealTimeBC6H](https://github.com/knarkowicz/GPURealTimeBC6H), under public domain. Modifications by Matias N. Goldberg
* [rg-etc1](https://github.com/richgel999/rg-etc1/), Copyright (c) 2012 Rich Geldreich, zlib license. Extensive modifications by Matias N. Goldberg to adapt it as a compute shader
* [stb_dxt](https://github.com/nothings/stb/blob/master/stb_dxt.h), under dual-license: A. MIT License
Copyright (c) 2017 Sean Barrett, B. Public Domain (www.unlicense.org). Original by fabian "ryg" giesen - ported to C by stb. Modifications by Matias N. Goldberg to adapt it as a compute shader
* EAC loosely inspired on [etc2_encoder](https://github.com/titilambert/packaging-efl/blob/master/src/static_libs/rg_etc/etc2_encoder.c), Copyright (C) 2014 Jean-Philippe ANDRE, 2-clause BSD license
* ETC2 T & H modes based on [etc2_encoder](https://github.com/titilambert/packaging-efl/blob/master/src/static_libs/rg_etc/etc2_encoder.c), Copyright (C) 2014 Jean-Philippe ANDRE, 2-clause BSD license. A couple minor bugfixes applied by Matias N. Goldberg. Modifications made by Matias N. Goldberg to adapt it as a compute shader
* ETC2 P very loosely based on [etc2_encoder](https://github.com/titilambert/packaging-efl/blob/master/src/static_libs/rg_etc/etc2_encoder.c), Copyright (C) 2014 Jean-Philippe ANDRE, 2-clause BSD license. Considerable rewrite by Matias N. Goldberg to enhance its quality.

```
