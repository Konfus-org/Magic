# GpuCulling

GpuCulling culls the instances of each view on the GPU and writes the indirect draws that the renderer
draws. It is a port of Bevy v0.20.1's GPU mesh preprocessing with two-phase occlusion culling, and of its depth
pyramid.

## What it does

The instances of one mesh in one batch, at one level of detail, are one draw. For each view, the gem writes the draws
that it keeps into the lists of `DrawLists`:

| List | What it holds |
| --- | --- |
| 0, early | The prepass instances in the frustum that the last frame's depth pyramid does not occlude |
| 1, late | The other instances in the frustum that this frame's depth pyramid does not occlude |
| 2 and after | One list for each shadow view (`CasterViews`), then one for each auxiliary view (`AuxiliaryViews`), such as the view of the sky's occlusion |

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
- The batches that do not draw in the prepass (glass and blended surfaces) go to the late culling, and their draws
  are in the late list only. The renderer draws them from that list after the prepass, as its transparency.
- The views of the lights are culled once the whole prepass is drawn, in `CullStage.LightViewSetup`. A shadow view
  keeps the instances that cast shadows. An auxiliary view keeps the opaque and masked batches.
- The first `CasterViews.MaskedViewCount` shadow views that a gem writes on the GPU, such as the near cascades of the
  sun, also keep only
  the casters whose shadow can fall on a surface that the camera sees: Bittner et al., "Shadow Caster Culling for
  Efficient Shadow Mapping", I3D 2011, the fragment mask of section 4.4 (`ReceiverMask.slang`). Each
  `ReceiverPixelStep`-th pixel of the camera's depth sets its texel in a 32x32 mask of each such view, and a caster
  draws when its light-space rectangle, grown by a texel, covers a set texel of the mask's pyramid. Glass and blended
  surfaces write no depth, so they are no receivers. A shadow view after them has no mask, and keeps each caster in
  its frustum.
- A GPU view that keeps no instance in a frame (`GpuCullView.IsSkipped`), such as a kept map of the sun that does
  not draw again, is skipped: its culling, its draws and its slots do no work, and its list has no draw.
- The depth pyramid holds the least depth of each 2x2 texels, as Bevy's single-pass downsampling makes it.

## Levels of detail

When a level of detail gem gives `MeshLods`, the gem picks one level for each instance, and the draws read the
levels' index buffer. It picks the coarsest level whose error on screen is less than `LodPixelError` pixels, as the
meshoptimizer README picks a level: one pixel at the depth `d` is `d * tan(fov / 2) * 2 / height` metres, where `d`
is the depth of the near side of the mesh's bounding sphere along the camera's view axis. The projection divides by
the depth, not by the distance. So a move to the side or up switches no level and no proxy, and each switch lies on a
plane parallel to the picture. A turn of the camera moves the switches of the meshes at the edges of the picture.

The gem also picks a coarser level while the level before it has more triangles than the pixels can show: fewer than
8 pixels of the disc of the instance's bounding sphere for each triangle, which is about 2 pixels for each triangle
that shows (Nanite aims at about one triangle for each pixel). The error does not say this for foliage: a level with
half of the triangles of its leaves is far off from the mesh, so its error allows it only when the tree is as small
as its proxy. The views of the lights use the same rule with their texels. The rule applies to each mesh, not
only to foliage. So a mesh with many small triangles, such as a prop with fine trim, can draw a level whose error is
more than `LodPixelError` pixels. In the camera's view, a mesh with a proxy does not take this rule: its coarse
levels have pruned leaves, and the switch to one of them changed the whole crown. It keeps the levels that its error
allows until it draws as its proxy.

The views of the lights pick their levels in another way. A view of the sun picks the coarsest level whose error is
less than its texels times `LodPixelError`. A view of a point or spot light, whose map is kept across frames, draws
each caster at its finest level. A shadow view takes each porous caster, such as a tree, 4 times coarser, about 2
levels, as Unreal Engine's `r.Shadow.FarShadowStaticMeshLODBias` coarsens far casters. A solid caster, such as the
terrain, receives its own shadow: a coarser level lies above the surface in each hollow and shadows it. So a solid
caster takes the level of its texels.

When a proxy gem gives `MeshProxies`, an instance draws as its proxy when its bounding sphere covers fewer pixels than 2
times the texels of a view of its proxy's atlas (1 time in a map of a light that is kept across frames). The culling
counts it into its batch's proxy key, after the keys of all the draw groups. Then the build writes one draw of six
vertices for each batch that kept a proxy, with all of the batch's proxy instances, into `DrawLists.ProxyArguments`,
with a count of 0 or 1 in `DrawLists.ProxyCounts`. The proxy gem gives the shaders that draw them. Only an instance of
an opaque or masked batch draws as its proxy: the other batches have no proxy draw, so their instances keep the mesh.

A view of the sun that follows the camera draws an instance as its proxy where the camera does, so a mesh's shadow on
itself does not change at another place than the mesh. A kept map of the sun switches by its texels.

### Cross-fades

A switch does not jump: over a band past each switch, to 1.3 times the switch's pixels, the instance draws two times, at
its finer and at its coarser level or proxy. The culling counts it into both keys, so a list has two slots for each
instance. A slot holds the instance's index in its low 24 bits, and the draw's fade in its high 8 bits: which of the two
draws it is, and the share of the pixels that the coarser draw takes. The two draws take the complementary pixels of a
4x4 Bayer pattern (`IsFadedOut` in `Shading/Mesh.slang`), as Unreal Engine's dithered LOD transition. In the camera's
view, the pattern turns each frame, so TAA blends the two draws. A view of the sun that follows the camera fades its
switches too, with a fixed pattern that the shadow filter blends. A kept map and the auxiliary views switch at once, and
so does a batch that blends or lets light through, as its pixel stage has no fade test. A world with 2^24 instances or
more is not culled.

## Settings

| Setting | Default | What it does |
| --- | --- | --- |
| `GpuCulling.LodPixelError` | 1 | The most pixels on screen that a level of detail may be off from its mesh. A larger value picks coarser levels. |
