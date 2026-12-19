# Impostors

The Impostors gem draws a mesh that many instances draw as an octahedral impostor when it is far away: one quad that
shows one picture of the mesh, from the nearest view of a grid over the whole sphere. It is a port of
[Godot-Octahedral-Impostors](https://github.com/wojtekpil/Godot-Octahedral-Impostors) (wojtekpil and K. S. Ernest
(iFire) Lee, MIT). The plugin's README names its source: Ryan Brucks, "Octahedral Impostors", shaderbits.com, 2018.

## How it plugs in

`Renderer` has two steps. `IRender<GpuWorld, MeshProxies>` runs once a frame, and gives the `MeshProxies`
record of `GpuCulling`:

- `Table` holds a `GpuImpostor` row for each mesh (`Impostors/Draw.slang`): its three atlases, its
  sampler, its 8 views a side and the texels of a view. A mesh with no impostor has 0 texels.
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
   opaque or masked. It bakes one mesh a frame, with the material of the mesh's first instance. Each of the 256 views is
   one draw of the mesh into its tile of the atlases, with the material shader's own `EvaluateMaterial`: the base colour
   with the coverage in alpha, the normal and the depth, and the occlusion and roughness. An impostor is not metallic,
   and its draw takes the diffuse transmission from the mesh's material. The bake and its mips run in the gem's own
   stage, before the culling, the prepass and the shadows that read the atlases in the same frame.
2. The GPU culling gem reads the texels. In the camera's view, an instance draws as its impostor when its bounding
   sphere is fewer pixels across than 2 times the texels of a view (`FrameTexels`). In a map of a light that is kept
   across frames, the test uses the texels of the map. The README of the GPU culling gem has the rule. The views
   of the sky's occlusion draw the meshes.
3. The gem's draw step and the shadow gem draw each list's impostor draws in one pass. The vertex stage turns the quad
   to the view's camera, or to the light of an orthographic map. In a camera's view, each impostor shows one view of the
   grid, from next to the horizon, and the view's normals and depths turn with the quad, as a billboard's do. So a move
   of the camera never switches a view, and the impostor does not snap. In a light's map, it shows the view nearest the
   light, so that the tree shadows itself. The quad covers only the mesh's box as its view sees it, not the square of
   the bounds' sphere, so a tall tree runs the pixel stage on fewer pixels. The quad grows past the box by half a texel
   of the coarsest level on each side: the levels spread the coverage of the silhouette that far. It cuts out what the
   view does not cover, and moves to the depth that the atlas holds, which it writes. Its surface goes into the
   G-buffer and through the renderer's lighting, so it is lit and shadowed as a mesh is.

## Vertex occlusion

The bake of an impostor reads the occlusion of the mesh's vertices, which Core bakes for a porous mesh
([Vertex occlusion](../../../../docs/RENDERING.md#vertex-occlusion)). The step bakes no impostor of a mesh while
`GpuWorld.IsOcclusionPending` is true for it.

## Limits

- A mesh that two materials draw bakes with the material of its first instance.
- The plugin reads its atlases at their first level. Here the atlases have mip levels down to 4 texels on a view's side,
  averaged in a compute pass (`Impostors/Mips.slang`), and the draw picks the level from how many texels of a view a
  pixel covers, as NVIDIA's "Improved Batching via Texture Atlases" (Wloka, 2004) does for an atlas.
- Each texel of the atlases holds its values times its coverage, and the draw divides them by the coverage. So the
  filter and the levels do not mix the empty texels around a view's silhouette into its edge.
- An impostor shows the view of the grid nearest the camera, not a blend of three. When the camera turns past the
  middle between two views, the picture changes to the next view in one frame.
- A mesh whose atlases are made keeps them while its model is on the GPU, also when fewer instances draw it. When
  the model unloads or the world is replaced, the gem asks for the atlases no more, and Core destroys them.
- An instance that moves keeps its impostor, but the impostor is the mesh's own: a mesh that bends does not.
- The memory: two RGBA8 atlases and one RG8 atlas of 8 views of `FrameTexels` a side, about 56 MB a mesh with their
  levels at 256. The cabin sample bakes six meshes, about 336 MB. Godot-Octahedral-Impostors' default of 256 with
  three RGBA8 atlases takes about 256 MB a mesh.

## Settings

The gem has no settings. `Renderer` keeps `FrameTexels` (256) and `MinInstances` (64) as constants.
