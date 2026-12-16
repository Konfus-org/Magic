# SSCMReflections

The SSCMReflections gem draws the world into a cube of light around each camera. Smooth surfaces reflect the cube of
the camera that sees them where the screen-space reflections miss, so a reflection shows what is off the screen and
behind the camera. The gem also gives the distances to what the cube shows, so each surface finds its own reflection in
it. The gem needs no probe and no placement. It follows the cube of Godot's `ReflectionProbe` in the update mode
`UPDATE_ALWAYS`, held at the camera (MIT). The notices name each source.

## How it plugs in

`Renderer` has three steps.

- `IRender<GpuWorld, CaptureViews>` asks Core for one capture view a frame for each camera: one face of its cube, from
  the cube's centre, with a field of view of 90 degrees.
- `IRender<CubeFaceInputs, Picture>` runs for each view.
  - For a capture view, it copies the lit picture into its face of its camera's cube, in nits, and the distance to what
    each texel shows into the alpha.
  - For a camera, of the window or of a render texture, it keeps where the camera is and counts the pixels that
    read the cube.
- `IRender<RenderView, ReflectionLight>` runs for each camera. It filters the camera's cube by roughness with the
  renderer's `EnvironmentFilter`, and gives the `ReflectionLight`: the light, the distances and the centre. The
  renderer's light step reads it on smooth surfaces in place of the sky's specular light.

A capture view is a full view at its own size. The culling draws its small instances as impostors. A step that needs
a camera's picture, such as the resolve, the post-processing and the screen-space reflections, does nothing for it. A
capture view does not read the cube, so the cube does not reflect itself.

## The cube

- A capture view draws at twice the size of a face, and the copy takes the mean of each block of 2 by 2 texels.
- Each active camera has its own cube. A frame draws one face of each, so each whole cube is new each 6 frames.
- All faces of a cube are drawn from one point, its centre: where the camera was when the first face started.
- A distance is that of the nearest surface in the block of a texel. The sky is at 65504 m.
- When the last face is new, the filter starts. It spreads its work over the next 6 frames.
- The cubes of a camera take two sets of maps in turn. The shading reads one set while the next cube fills the other, so
  the light, the distances and the centre are always of one cube.
- The gem gives no light before the first filter ends. A cube starts over when the render graph does not hold it: its
  camera appears, a camera that draws before it comes or goes, the world is replaced, or a `flush` runs.

## What a surface reflects

| Perceptual roughness | Reflection |
| --- | --- |
| Under 0.3 | The screen-space reflections. Where their rays miss, the cube. |
| 0.3 to 0.55 | The cube. |
| 0.55 to 0.6 | The cube, which fades into the sky's light. |
| Over 0.6 | The sky's light. |

The camera does not see all that a surface reflects. So the renderer's light step follows each reflection from its
surface through the distances. The end of the path decides the light:

| The path | The light |
| --- | --- |
| Meets a surface that the cube shows | The cube's light of that point |
| Leaves to the sky | The cube's light of the sky |
| Goes behind what the cube shows, for less than 0.25 m | The same as with no hidden part |
| Goes behind what the cube shows, for 1 m or more | The cube's light beside the edge that hides the path, if the path ends near that edge. If not, the sky's light, which the sky occlusion dims, and at least a part of the ambient floor. |

Between 0.25 m and 1 m, the light goes from the one to the other. From outside a house, a shiny thing in a room thus
reflects a dim light, and not the sun on the ground around the camera.

The part of the ambient floor is an estimate of surfaces that the camera cannot see: they reflect 0.18 of it, the middle
grey that the auto exposure takes as the mean of a scene. The estimate can be a little brighter or darker than what is
there.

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

A smooth pixel also pays for the paths of its reflections: 3 on a solid surface, and 1 on a layer of glass. The
renderer's `ReflectionTrace.slang` holds these counts.

`Renderer` holds the size of a face, the roughness range and the counts before a stop as constants.

## Debug views

Each view shows the six faces of the cube over the picture: +X, -X and +Y on top, then -Y, +Z and -Z.

| View | Shows |
| --- | --- |
| `SSCMReflections.Faces` | The light |
| `SSCMReflections.Distances` | The distances: 0 m is white, 4 m is half of it, and the sky is black |

## Limits

- The cube holds only what the camera sees. A surface in a room that the camera looks into from outside reflects little
  of the room. The reflection of the room comes in when the camera comes near the door.
- A face has 128 texels a side, so the edge of a near object is rough in a mirror.
- A satin surface, with a perceptual roughness of about 0.5, can show a fine grain at the edges of what it reflects. The
  temporal anti-aliasing removes most of it.
- A change in the world shows in the cube 6 frames later at most, and in the filtered light 6 frames after that.
- While a debug view of the surfaces shows, the capture views draw it into the cube. The reflections show it for
  about 12 frames after the debug view closes.
