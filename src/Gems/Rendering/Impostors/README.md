# Impostors

The Impostors gem draws a mesh that many instances draw as an octahedral impostor when it is far away: one quad that
blends three pictures of the mesh, from the views of a grid over the upper half of the sphere. It is a port of
[Godot-Octahedral-Impostors](https://github.com/wojtekpil/Godot-Octahedral-Impostors) (wojtekpil and K. S. Ernest
(iFire) Lee, MIT). The plugin's README names its source: Ryan Brucks, "Octahedral Impostors", shaderbits.com, 2018.

## How it plugs in

`Renderer` has two steps. `IRender<GpuWorld, MeshProxies>` runs once a frame, and gives the `MeshProxies`
record of `GpuCulling`:

- `Table` holds a `GpuImpostor` row for each mesh (`Impostors/Draw.slang`): its three atlases, its
  sampler, its 16 views a side and the texels of a view. A mesh with no impostor has 0 texels.
- `Texels` holds the texels of a view of each mesh's impostor, for the culling.
- The entries draw the quads that the culling keeps: `DrawImpostorVertex` and the pixel entry of a shadow map
  (`Impostors/Draw.slang`).

`IRenderFrom<ImpostorDrawInputs>` runs one time for each view. It draws the impostor draws of the view into the
renderer's `GBuffer`, after the renderer's batches of the same list. The early list draws in
`DeferredStage.PrepassEarly`, and the late list in `DeferredStage.PrepassLate`.

```mermaid
flowchart LR
    S[GpuWorld: the instances of each mesh] --> B[Bake: one mesh a frame]
    B --> T[Table and atlases]
    T --> C[Culling: an instance small on screen goes to its batch's impostor draw]
    C --> P[Prepass, shadow maps]
```

1. The step bakes a mesh when at least `MinInstances` instances draw it and the material of its first instance is
   opaque or masked. It bakes one mesh a frame, with the material of the mesh's first instance. Each of the 256 views
   is one draw of the mesh into its tile of the atlases, with the material shader's own `EvaluateMaterial`: the base
   colour with the coverage in alpha, the normal and the depth, and the occlusion, roughness and metallic. The bake
   and its mips run in the gem's own stage, before the culling, the prepass and the shadows that read the atlases in
   the same frame.
2. The GPU culling gem reads the texels. In the camera's view, an instance draws as its impostor when its bounding
   sphere is fewer pixels across than 2 times the texels of a view (`FrameTexels`). In a map of a light, the test
   uses the texels of the map. The README of the GPU culling gem has the rule. The views of the sky's occlusion draw
   the meshes.
3. The gem's draw step and the shadow gem draw each list's impostor draws in one pass. The vertex stage turns the
   quad to the view's camera, or to the light of an orthographic map, and picks the three views of the grid nearest
   it. The pixel stage blends the three views, cuts out what they do not cover, and moves to the depth that the atlas
   holds, which it writes. Its surface goes into the G-buffer and through the renderer's lighting, so it is lit and
   shadowed as a mesh is.

## Limits

- A mesh that two materials draw bakes with the material of its first instance.
- The plugin reads its atlases at their first level. Here the atlases have mip levels down to 4 texels on a view's side,
  averaged by coverage in a compute pass (`Impostors/Mips.slang`), and the draw picks the level from how many texels of a
  view a pixel covers, as NVIDIA's "Improved Batching via Texture Atlases" (Wloka, 2004) does for an atlas.
- A mesh whose atlases are made keeps them while its model is on the GPU, also when fewer instances draw it. When
  the model unloads or the world is replaced, the gem asks for the atlases no more, and Core destroys them.
- An instance that moves keeps its impostor, but the impostor is the mesh's own: a mesh that bends does not.
- The memory: three RGBA8 atlases of 16 views of `FrameTexels` a side, about 21 MB each with their levels at the default
  128.

## Settings

The gem has no settings. `Renderer` keeps `FrameTexels` (128) and `MinInstances` (64) as constants.
