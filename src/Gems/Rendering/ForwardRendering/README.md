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
| Sky occlusion volumes (`SkyVolumes.slang`) | Written for Magic. The design, a box with a blend distance and a priority, is Unity HDRP's local Volume, applied at each pixel as Unreal's lighting volumes are. No code of either is used |

`THIRD-PARTY-NOTICES.md` holds the licences.

## Settings

`ForwardRenderingSettings` (category `Rendering`): `Resolution`, `RenderScale`, `FieldOfView`, `Ev100`,
`AmbientLuminance`, and in the category `ForwardRendering`, `DepthViewFar`. Its debug views are registered with Core's `DebugViews` ([Rendering](../../../../docs/RENDERING.md#debug-views)).

## Contact shadows

Between the prepass and the forward pass, a compute pass marches a short ray from each pixel through the prepass
depth towards the view's directional light, the sun or the moon, and writes the part of the light that passes into a
mask: Bevy's contact shadows. The forward shading multiplies the light's shadow by it. They catch the shadows where
two surfaces meet that the shadow map is too coarse to hold, such as the seam of a roof and a wall.
`Rendering.ContactShadowSteps` (16, 0 for none), `ContactShadowLength` (0.3 m) and `ContactShadowThickness` (0.1 m)
are Bevy's `linear_steps`, `length` and `thickness`. The debug view `ForwardRendering.ContactShadows` shows the mask.
The pass costs about 0.2 to 0.3 ms at 1600 x 900 in Optimize. A seam whose occluder lies along the light, so that the
camera sees it edge on, keeps a little of the leak: the march finds no depth in front of it.

## Sky occlusion volumes

Each entity with a Core `Volume` and a `SkyOcclusionVolume` scales the sky's diffuse and specular light inside its
box, on top of the sky occlusion gem's map. The renderer uploads the boxes each frame in order of `Priority`, the
lowest first, and each pixel that reads the sky's light moves the light towards each box's values by the box's weight:
1 at `BlendDistance` or more inside the box, down to 0 at a face. The screen-space reflections scale the sky's light
where a ray misses in the same way. The debug view `ForwardRendering.SkyVolumeWeight` shows the largest weight at
each surface.

The blend is inside the box, so place the boxes by these rules:

- A face that ends in a wall is at least `BlendDistance` past the wall's inner face, and in front of its outer face.
  A face nearer than that lets part of the sky's light onto the inner face.
- Two boxes that meet overlap by at least `BlendDistance`. Where both blends fall on one point, each lets part of the
  sky through, and the parts multiply: two half weights leave a quarter of the sky's light.
- No face comes out through a roof or a wall, or the outside loses the sky's light.

At most 64 volumes apply (`Renderer.MaxSkyVolumes`), as each pixel tests each one. A world with more logs a warning one
time, and the volumes of the highest priority are left out.

## Limits

- The transmissive and transparent instances are sorted on the CPU and draw the full mesh, not culled.
- A screenshot is taken before the failure banner.
