# Volumes

The Volumes gem applies the point effects of the world's volumes to the surfaces of each view.

## Steps

`Renderer` has two steps:

- `IRenderFrom<VolumesSceneInputs>` runs one time for each frame. It collects the point effects of Core's scene.
- `IRenderFrom<VolumesViewInputs>` runs for each view. It uploads the rows of the effects that the view sees. Then
  one pass, "Volumes of the surfaces", writes the effects at each surface into Core's surface images
  (`SurfaceImages.cs`), for the opaque surface and each transparency layer. No gem takes a record from this gem, so the
  gems that read the images do not know it. The pass runs only for an effect that the view sees.

List the gem before the sky occlusion gem in a project. Then it writes `EnvironmentVisibility` first, and the sky occlusion
gem skips the march where the volumes leave none of the sky's light. In another order, the picture is the same, and
the march runs on each surface.

## Point effects

Each entity with a Core `PostProcessing` gives its effect materials to the gem. With a `Volume` on the entity,
the effects hold inside the volume's shape. With none, they hold everywhere, under each volume.

The view step uploads a row for each effect of each volume that a view sees: where the volume is, and the params of the
material. The rows of one effect are in order of `Priority`, the lowest first. A shader reads an effect at a point
with `GetPointEffect`. Each volume moves the params towards its own by its weight: 1 at `BlendDistance` or more
inside its shape, down to 0 at its surface. After the rows, the buffer holds the face planes of the convex volumes,
at most 64 for each (`ConvexHull.MaxPlanes`). `Volume.GetWeight` of Core gives the same weight on the CPU.

`SkyOcclusionEffect` scales the sky's diffuse and specular light, on top of the sky occlusion gem's map. The gem
writes it into the red and green of `EnvironmentVisibility`, and the sky occlusion gem multiplies its map into each channel.
The renderer's light applies the image to each surface. The screen-space reflections scale the sky's light where
a ray misses in the same way. The blue channel, the light that a surface lets through, takes the map only.

Each roofed room needs a volume with `SkyOcclusionEffect`. The sky occlusion map holds heights only, so it cannot
tell a room from the ground under an eave. It takes each roof as thin, so that the ground under an eave has the sky's
light, and a room with no volume has that light too.

The blend is inside the shape, so place the boxes of `SkyOcclusionEffect` by these rules:

- A face that ends in a wall is at least `BlendDistance` past the wall's inner face, and in front of its outer face.
  A face nearer than that lets part of the sky's light onto the inner face.
- Two boxes that meet overlap by at least `BlendDistance`. Where both blends fall on one point, each lets part of the
  sky through, and the parts multiply: two half weights leave a quarter of the sky's light.
- No face comes out through a roof or a wall, or the outside loses the sky's light.

`AmbianceEffect` sets the ambiance inside a volume, or everywhere with no volume: a `color`, a `luminance` in nits
that occlusion takes away, and a floor in nits that no occlusion takes away. The floor is `share` nits for each lux
that the world's light gives the ground, clamped from `floor` to `ceiling`: a `share` of 0 gives a fixed floor, and a
room that the sun lights only through its door and windows takes a small share. The gem writes it into
`AmbientLight` and `AmbientFloor`, which the renderer's light reads. At a point, both take the place of the
renderer's by the weight of the effect there. A material gives 0 to each value that it leaves out, so it sets each
one: a ceiling of 0 gives no floor. With the renderer's `Rendering.IsAmbientFloorLit` off, as in the visual tests,
the fixed floor holds everywhere and the ambiance's floor does not apply. The `Volumes` domain and the cabin's room
of MountainCabin show them.

An effect whose shader implements `IPixelEffect` or `ICameraEffect` is not a point effect and has no rows. The forward
renderer blends its params at the camera of each view (`CameraView.CameraEffects`), for the gem that applies it.

At most 64 volumes of one effect apply (`PointEffects.MaxVolumes`), as each pixel tests each one. A world with more
logs a warning one time, and the volumes of the highest priority are left out.
