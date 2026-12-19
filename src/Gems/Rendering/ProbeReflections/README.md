# ProbeReflections

Reflection probes. An entity with a Core `Reflection` and a `Transform` is a probe at the entity's place. The gem draws
two cubes from there: the light, and the distance to the nearest surface of each texel. A smooth surface within the
probe's `Radius` that the probe sees reflects the light cube in place of the room light fill of DeferredRendering. The
probe gives specular light only: it does not light the surfaces round it.

Put a probe in the middle of a room, or near the reflective surfaces that need it. The probe needs no box to fit.

## The light of a probe

The shading (`get_probe_specular` in `DeferredRendering/PbrFunctions.slang`) does three things for each probe whose
radius holds the surface:

1. **Sight.** It tests the surface against the distance cube, as against a shadow map. The surface moves out along its
   normal by the footprint of one texel, so it does not shade itself. A surface behind a wall is farther than the wall,
   so the probe's light stops at the walls.
2. **Parallax.** It reads the distance cube once along the reflection, and takes the room as a sphere at that distance
   round the probe. It reads the light cube where the reflection meets that sphere, so a smooth surface shows the walls
   in their place. A thing nearer the probe than the walls behind it is less exactly in its place. Where the
   reflection does not meet the sphere, the shading reads the light cube at the point of the reflection nearest the
   sphere, so the reflection shows no seam.
3. **Blend.** The weight of the probe is its fade over the last `Blend` metres of its radius times its sight. Where the
   weights of the probes sum to more than 1, they are scaled to 1. What they leave goes to the light behind them: the
   sky, or the room light fill.

## Cost

- A world with no probe costs nothing.
- Each camera's view reads at most 8 probes whose spheres it sees, nearest first.
- A probe draws its cubes again only when the view first sees it, when it moves, when the sun turns more than 5
  degrees, or when the graph loses a cube. It draws one face a frame, as a capture view of 256 by 256 pixels, and
  filters the light cube once, in the frame after its last face, into its specular map.
- A probe has two distance cubes. While it draws its cubes again, the shading keeps the light, the distance cube and
  the centre of its last whole cube, so the three agree. It takes the new ones in the frame that the filter makes the
  new light.
- A probe out of view keeps its cubes and records nothing.
- At each surface within a probe's radius, the shading does two gathers of the distance cube, one for the sight and one
  for the parallax, and reads the light cube once.

## Steps

- `IRender<GpuWorld, CaptureViews>`: the capture view of the face that this frame draws.
- `IRender<ProbeFaceInputs, Picture>`: copies the capture view's picture into its face of the light cube, in nits,
  and the distance to the nearest surface of each texel into its face of the distance cube. Each pixel is first
  clamped to 16 times the view's white, so a lamp or the sun stays a highlight and does not light the whole blur.
- `IRender<RenderView, ReflectionProbes>`: the probes that the view sees, with their cubes, for the shading.

## Debug view

`ProbeReflections.Faces` shows the six faces of the nearest probe's light cube: +X, -X and +Y on top, -Y, +Z and -Z
below.
