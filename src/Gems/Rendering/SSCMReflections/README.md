# SSCMReflections

The SSCMReflections gem draws the world into a cube of light around each camera. Smooth surfaces reflect the cube of
the camera that sees them where the screen-space reflections miss, so a reflection shows what is off the screen and
behind the camera. The gem needs no probe and no placement. It follows the cube of Godot's `ReflectionProbe` in the
update mode `UPDATE_ALWAYS`, held at the camera with no box projection (MIT). The notices name each source.

## How it plugs in

`Renderer` has three steps.

- `IRender<GpuWorld, CaptureViews>` asks Core for one capture view a frame for each camera: one face of its cube, at the
  camera's position, with a field of view of 90 degrees.
- `IRender<CubeFaceInputs, Picture>` runs for each view.
  - For a capture view, it copies the lit picture into its face of its camera's cube, in nits.
  - For a camera, of the window or of a render texture, it places the cube at the camera and counts the pixels that
    read the cube.
- `IRender<RenderView, ReflectionLight>` runs for each camera. It filters the camera's cube by roughness with the
  renderer's `EnvironmentFilter`, and gives the `ReflectionLight`. The renderer's light step reads it on smooth
  surfaces in place of the sky's specular light.

A capture view is a full view at its own size. The culling draws its small instances as impostors. A step that needs
a camera's picture, such as the resolve, the post-processing and the screen-space reflections, does nothing for it. A
capture view does not read the cube, so the cube does not reflect itself.

## The cube

- A capture view draws at twice the size of a face, and the copy takes the mean of each block of 2 by 2 texels.
- Each active camera has its own cube. A frame draws one face of each, so each whole cube is new each 6 frames.
- When the last face is new, the filter starts. It spreads its work over the next 6 frames.
- The gem gives no light before the first filter ends. A cube starts over when the render graph does not hold it: its
  camera appears, a camera that draws before it comes or goes, the world is replaced, or a `flush` runs.

## What a surface reflects

| Perceptual roughness | Reflection |
| --- | --- |
| Under 0.3 | The screen-space reflections. Where their rays miss, the cube. |
| 0.3 to 0.55 | The cube. |
| 0.55 to 0.6 | The cube, which fades into the sky's light. |
| Over 0.6 | The sky's light. |

The sky's occlusion does not dim the cube's light. The specular occlusion of the ambient occlusion dims it at contacts
and corners, but not on a surface with a perceptual roughness of 0.1 or less.

## Cost

Each camera pays for its own cube. While no pixel of a camera's view reads its cube, the gem asks for no capture view
of the cube and gives no light. The camera then pays only for the count.

- The count takes each pixel of the camera's view whose solid surface or glass is under the roughness of the table
  above, with a part of its specular light that the screen-space reflections leave.
- The gem reads the count back a few frames later, with no stall. It starts no new count while one is on its way.
- After some counts in a row with no pixel, the cube stops. When a pixel needs it again, the cube starts over, so an
  old cube never shows.

`Renderer` holds the size of a face, the roughness range and the counts before a stop as constants.

## Debug view

`SSCMReflections.Faces` shows the six faces of the cube over the picture: +X, -X and +Y on top, then -Y, +Z and -Z.

## Limits

- The cube is seen from the camera, not from the surface. A reflection of a near object is in the wrong place. The
  screen-space reflections cover near objects that are on the screen.
- A change in the world shows in the cube 6 frames later at most, and in the filtered light 6 frames after that.
- While a debug view of the surfaces shows, the capture views draw it into the cube. The reflections show it for
  about 12 frames after the debug view closes.
