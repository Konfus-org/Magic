# Third-party notices

The shaders in `Resources/Shaders/Impostors/` (`Octahedral`, `Bake` and `Draw`) and the bake in `Renderer.cs` are ports of
Godot-Octahedral-Impostors (https://github.com/wojtekpil/Godot-Octahedral-Impostors), branch `master`:

- `addons/octahedral_impostors/materials/shaders/ImpostorShader.shader`: the octahedral grid, `FrameXYToRay`,
  `SpriteProjection`, `quadBlendWieghts`, `vertex()`, `blendedColor()` and `fragment()`.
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
- The port writes the normal with the same encoding in each view's own basis (`get_frame_basis`), decodes each of
  the three views' normals in its own basis, and blends them in the mesh's space. Line 219's parallax direction uses
  the quad's basis from `get_frame_basis` for the same reason.

A test of the two decodes, at the `cabin-trees` pose with `FrameTexels` 256 and the renderer's normal view, on the
pixels where the two decodes differ by more than 2 degrees: the median angle to the mesh's own normal is 48.9 degrees
with the source's decode and 39.8 with the port's on the aspen, and 47.4 and 39.8 on the firs behind the cabin. Both are
far from the mesh's normal on needles and leaves, which the atlas cannot hold at a pixel's size.

## Other changes from the source

- The bake draws each view with the view's basis mapped to the atlas, which mirrors the mesh as Magic's cameras draw
  it, so the bake takes a fragment's front face as its back face (`Bake.slang`).
- Each pixel moves along the view to the depth that the atlas holds and writes that depth, as the pixel depth offset of
  Ryan Brucks' octahedral impostors does (shaderbits.com, 2018, which the plugin's README names). Without it, the flat
  quad in a map of the sun shadows the half of the camera's quad behind the pivot.
- The view's basis has a case for a view from straight above, as the source's has for one from straight below.
- The grid is over the upper half of the sphere only: the source's `isFullSphere`, with its `VecToSphereOct` and
  `OctaSphereEnc`, is not ported.
- The first view of the blend is held one view from the grid's last row and column, so that its third view is on the
  grid.
- The atlases have mip levels, and the draw picks one from the screen size of a view, where the plugin reads level 0
  (`textureLod(atlasTexture, uv_quad_a, 0.0f)`), after Wloka, "Improved Batching via Texture Atlases", NVIDIA, 2004.
