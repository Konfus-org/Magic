# ForwardRendering

The renderer. It keeps the world on the GPU and draws each view with Bevy's clustered forward renderer: a depth,
normal and motion prepass, then the forward passes that light each surface with the clustered lights, the shadows, the
ambient occlusion, the sky's light and the light that bounces. It shows each view in the window or in a render
texture. The other rendering gems add to it through records ([Rendering](../../../../docs/RENDERING.md)).

## Steps

| Step | Takes | Gives |
| --- | --- | --- |
| Scene | The world from the game thread | `RenderViews`, `GpuScene` |
| View | `RenderViews`, `GpuScene`, `TemporalJitter?` | `ForwardView` |
| Draw | `ForwardView`, `GpuScene`, `DrawLists`, and the records of the light gems | `LitPicture` |
| Output | `ForwardView`, `LitPicture`, `ResolvedPicture?`, `DisplayPicture?` | The window, the screenshots |

The renderer needs a culling gem for its `DrawLists`.

## What it ports

| Part | Source |
| --- | --- |
| Clustered lights, PBR lighting, prepass, transmission, alpha modes | Bevy v0.20.1 `bevy_pbr`, MIT or Apache-2.0 |
| Light clusters on the CPU | Bevy's `assign.rs` |
| Full-screen triangle | Bevy's `fullscreen_vertex_shader` |
| Failure banner and failure table | Magic's own deferred renderer, on dev |
| Contact shadows of the sun or the moon (`ContactShadows.slang`) | Bevy v0.20.1 `contact_shadows.rs` and `calculate_contact_shadow` of `pbr_functions.wesl`, in a compute pass of its own; the depth ray march (`Raymarch.slang`) is Bevy's `ssr/raymarch.wesl` |
| Point effects of volumes (`Effect/IPointEffect.slang` of the shader library) | Written for Magic. The design, a box with a blend distance and a priority, is Unity HDRP's local Volume, applied at each pixel as Unreal's lighting volumes are. No code of either is used |

`THIRD-PARTY-NOTICES.md` holds the licences.

## Settings

`ForwardRenderingSettings` (category `Rendering`): `Resolution`, `RenderScale`, `FieldOfView`, `Ev100`,
`AmbientLuminance`, and in the category `ForwardRendering`, `DepthViewFar`. Its debug views are registered with Core's `DebugViews` ([Rendering](../../../../docs/RENDERING.md#debug-views)).

## Contact shadows

Between the prepass and the forward pass, a compute pass marches a short ray from each pixel through the prepass
depth towards the view's directional light, the sun or the moon, and writes the part of the light that passes into a
mask: Bevy's contact shadows. The forward shading multiplies the light's shadow by it. They catch the shadows where
two surfaces meet that the shadow map is too coarse to hold, such as the seam of a roof and a wall.
`Rendering.ContactShadowSteps` (8, 0 for none), `ContactShadowLength` (0.3 m) and `ContactShadowThickness` (0.1 m)
are Bevy's `linear_steps`, `length` and `thickness`. The debug view `ForwardRendering.ContactShadows` shows the mask.
The pass costs about 0.2 to 0.3 ms at 1600 x 900 in Optimize. A seam whose occluder lies along the light, so that the
camera sees it edge on, keeps a little of the leak: the march finds no depth in front of it.
A surface that the prepass does not draw, such as glass, takes no contact shadow: the mask at its pixel is that of
the surface behind it.

## Point effects

Each entity with a Core `PostProcessing` gives its effect materials to the renderer. With a `Volume` on the entity,
the effects hold inside the volume's shape. With none, they hold everywhere, under each volume.

The renderer uploads a row for each effect of each volume that a view sees: where the volume is, and the params of the
material. The rows of one effect are in order of `Priority`, the lowest first. A shader reads an effect at a point
with `GetPointEffect`. Each volume moves the params towards its own by its weight: 1 at `BlendDistance` or more
inside its shape, down to 0 at its surface. After the rows, the buffer holds the face planes of the convex volumes,
at most 64 for each (`ConvexHull.MaxPlanes`). `Volume.GetWeight` of Core gives the same weight on the CPU.

`SkyOcclusionEffect` is the renderer's own point effect. It scales the sky's diffuse and specular light, on top of the
sky occlusion gem's map. The screen-space reflections scale the sky's light where a ray misses in the same way. The
debug view `ForwardRendering.SkyVolumeWeight` shows how much of the effect holds at each surface.

Each roofed room needs a volume with `SkyOcclusionEffect`. The sky occlusion map holds heights only, so it cannot
tell a room from the ground under an eave. It takes each roof as thin, so that the ground under an eave has the sky's
light, and a room with no volume has that light too.

The blend is inside the shape, so place the boxes of `SkyOcclusionEffect` by these rules:

- A face that ends in a wall is at least `BlendDistance` past the wall's inner face, and in front of its outer face.
  A face nearer than that lets part of the sky's light onto the inner face.
- Two boxes that meet overlap by at least `BlendDistance`. Where both blends fall on one point, each lets part of the
  sky through, and the parts multiply: two half weights leave a quarter of the sky's light.
- No face comes out through a roof or a wall, or the outside loses the sky's light.

`AmbientEffect` sets the ambient light inside a volume: a `color`, a `luminance` in nits that occlusion takes away,
and a `floor` in nits that no occlusion takes away. At a point, the light takes the place of the scene's ambient
light by the weight of the effect there. The floor takes the place of the renderer's ambient floor only where it is
the larger of the two, so a volume lifts the floor and does not lower it. The `Volumes` domain of MountainCabin
shows one.

An effect whose shader implements `IPixelEffect` or `ICameraEffect` is not a point effect and has no rows. The
renderer blends its params at the camera of each view (`ForwardView.CameraEffects`), for the gem that applies it.

At most 64 volumes of one effect apply (`PointEffects.MaxVolumes`), as each pixel tests each one. A world with more
logs a warning one time, and the volumes of the highest priority are left out.

## Limits

- The transmissive and transparent instances are sorted on the CPU and draw the full mesh, not culled.
- A screenshot is taken before the failure banner.
