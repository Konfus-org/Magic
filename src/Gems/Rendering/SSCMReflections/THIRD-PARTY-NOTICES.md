# Third-party notices

The SSCMReflections gem copies no code. It follows the techniques below.

## Godot Engine

- Source: https://github.com/godotengine/godot.
- Technique: `ReflectionProbe` with the update mode `UPDATE_ALWAYS`, which draws the world into a cube again each
  frame. A probe that follows the camera, with no box projection, is the cube of this gem.
- Licence: MIT.

## Bevy

- Source: https://github.com/bevyengine/bevy, v0.20.1.
- Technique: the directions of the texels of a cube face, `sample_cube_dir` in `crates/bevy_pbr/src/render/utils.wesl`.
  The gem turns each capture view to them. The DeferredRendering gem's notices hold the port and its licence.
- Licence: MIT or Apache-2.0, used under MIT.
