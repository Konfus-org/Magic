# GpuCulling

GpuCulling culls the instances of each view on the GPU and writes the indirect draws that the forward renderer
draws. It is a port of Bevy v0.20.1's GPU mesh preprocessing with two-phase occlusion culling, and of its depth
pyramid.

## What it does

Each instance is one draw. For each view, the gem writes the draws that it keeps into the lists of `DrawLists`:

| List | What it holds |
| --- | --- |
| 0, early | The prepass instances in the frustum that the last frame's depth pyramid does not occlude |
| 1, late | The other instances in the frustum that this frame's depth pyramid does not occlude |
| 2 and after | One list for each shadow view, then one for each view of the sky's occlusion |

The passes run in this order:

```mermaid
flowchart LR
    A[Cull early] --> B[Prepass early]
    B --> C[Depth pyramid early]
    C --> D[Cull late]
    D --> E[Prepass late]
    E --> F[Depth pyramid late, for the next frame]
```

- The early culling tests each instance against the depth pyramid of the last frame, with the last frame's
  transform and view. After a reset of the view, it occludes nothing.
- The batches that do not draw in the prepass (glass and blended surfaces) go to the late culling, and draw from the
  late list only.
- The views of the lights are culled once the whole prepass is drawn, in `ForwardStages.ShadowSetup`. A shadow view
  keeps the instances that cast shadows. A view of the sky's occlusion keeps the reflective batches.
- A shadow view also keeps only the casters whose shadow can fall on a surface that the camera sees: Bittner et al.,
  "Shadow Caster Culling for Efficient Shadow Mapping", I3D 2011, the fragment mask of section 4.4 (`ReceiverMask.slang`).
  Each `ReceiverPixelStep`-th pixel of the camera's depth sets its texel in a 32x32 mask of each shadow view, and a
  caster draws when its light-space rectangle, grown by a texel, covers a set texel of the mask's pyramid. Glass and
  blended surfaces write no depth, so they are no receivers.
- The depth pyramid holds the least depth of each 2x2 texels, as Bevy's single-pass downsampling makes it.

## Levels of detail

When a level of detail gem gives `MeshLods`, the gem picks one level for each instance, and the draws read the
levels' index buffer. It picks the coarsest level whose error on screen is less than `LodPixelError` pixels, as the
meshoptimizer README picks a level: one pixel at the distance `d` is `d * tan(fov / 2) * 2 / height` metres, where `d`
is the distance from the camera to the near side of the mesh's bounding sphere.

The gem also picks a coarser level while the level before it has more triangles than the pixels can show: fewer than
8 pixels of the disc of the instance's bounding sphere for each triangle, which is about 2 pixels for each triangle
that shows (Nanite aims at about one triangle for each pixel). The error does not say this for foliage: a level with
half of the triangles of its leaves is far off from the mesh, so its error allows it only when the tree is as small
as its impostor. The views of the lights use the same rule with their texels. The rule applies to each mesh, not
only to foliage. So a mesh with many small triangles, such as a prop with fine trim, can draw a level whose error is
more than `LodPixelError` pixels.

The views of the lights pick their levels in another way. A view of the sun picks the coarsest level whose error is
less than its texels times `LodPixelError`. A view of a point or spot light, whose map is kept across frames, draws
each caster at its finest level. A shadow view takes each caster 4 times coarser, about 2 levels, as Unreal Engine's
`r.Shadow.FarShadowStaticMeshLODBias` coarsens far casters.

An instance draws as its impostor when its bounding sphere covers fewer pixels than 2 times the
texels of a view of its impostor's atlas. The culling counts it
into its batch's impostor key, after the keys of all the draw groups. Then the build writes one draw of six vertices
for each batch that kept an impostor, with all of the batch's impostor instances, into `DrawLists.ImpostorArguments`,
with a count of 0 or 1 in `DrawLists.ImpostorCounts`. An impostor gem gives the shaders that draw them.

## Settings

| Setting | Default | What it does |
| --- | --- | --- |
| `GpuCulling.LodPixelError` | 1 | The most pixels on screen that a level of detail may be off from its mesh. A larger value picks coarser levels. |
| `GpuCulling.CullsCastersByReceivers` | true | Keeps in each shadow view only the casters whose shadow can fall on a surface that the camera sees. |
| `GpuCulling.ReceiverPixelStep` | 2 | The pixels from one pixel of the camera's depth that marks the receivers to the next, along each axis. 2 does a quarter of the work of 1. A larger step can miss a receiver that is thinner than the step. |
