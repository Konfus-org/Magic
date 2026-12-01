# LevelsOfDetail

The gem makes the levels of detail of each mesh of the scene, and keeps them on the GPU for the culling. It uses
[meshoptimizer](https://github.com/zeux/meshoptimizer) `v1.3`, which the build gets and builds from source.

## What it gives

The step `IRender<LodInputs, MeshLods>` runs once a frame on the scene of the forward renderer. It gives a
`MeshLods` record (`ForwardRendering/Records.cs`):

- `Levels` holds a `GpuMeshLods` row for each mesh of `GpuScene.MeshList`, by the index of the mesh.
- `Indices` holds the indices of each level of each mesh, level 0 too. The indices are into the vertices of their
  mesh. Draw them with the vertex offset of the mesh.

A row is 144 bytes. Its Slang twin is `GpuMeshLods` in `GpuCulling/Cull.slang`:

| Field | Meaning |
| --- | --- |
| `level_count` | The levels that the row uses, 1 to 8. |
| `impostor_distance` | Always 0, and not read: an impostor gem's table picks the impostors. |
| `pad0`, `pad1` | Not used. |
| 8 levels | Each level: `first_index` and `index_count` in `Indices`, `error`, and `pad`. |

Level 0 is the mesh itself, with an error of 0. Each level after it has about half the indices of the level before.
The error of a level is how far its surface can be from the mesh, in the metres of the mesh, before the transform of
the instance. Scale it by the instance's transform before you compare it with a size on the screen.

## How it makes the levels

```mermaid
flowchart LR
    A[Model loads] --> B[LevelsPreprocessor on a worker]
    B --> C[Cache, by the version of the model]
    D[Mesh comes into the scene] --> E[Pass copies level 0 from the scene's pool]
    C --> F[Levels go into the pool in a later frame]
    E --> G[Row of the mesh]
    F --> G
```

1. The gem registers `LevelsPreprocessor` with `AssetManager`. It runs on each model that loads, on a worker, and the
   asset cache keeps its result under the version of the model.
2. For each mesh, the preprocessor calls `meshopt_simplify` on the level before, with a target of half its indices
   and no error limit. It keeps the border of the mesh (`meshopt_SimplifyLockBorder`), so that the meshes of a model
   do not crack apart. It removes the small parts that the level would make too small (`meshopt_SimplifyPrune`). It
   optimises each level for the vertex cache (`meshopt_optimizeVertexCache`).
3. A step that keeps more than 80% of the level before stalled, as foliage does: its leaves are many small parts,
   each with a border. The preprocessor makes that step again with `meshopt_simplifySloppy`, which ignores the
   topology, as meshoptimizer's README advises.
4. A mesh that shares a vertex position with another mesh of its model is joined to it, as the tiles of the MeshTiles
   gem are. The pruning and `meshopt_simplifySloppy` without a lock move or remove the border, so a joined mesh uses
   neither: it keeps a stalled step as it is. Each level of a joined mesh must keep each edge of its border. A level
   that does not stops the chain, and the log gives an error.
5. The chain stops at 8 levels, or when the simplifier can remove no more triangles.
6. The error of a level is the sum of the errors of the steps to it, because each level is made from the level
   before. `meshopt_simplifyScale` turns it into the metres of the mesh.
7. When a mesh comes into the scene, the compute pass `CopyIndices` copies its indices from the scene's index pool
   into the pool of the gem. The mesh then has one level in the same frame.
8. When the levels of its model load, the gem sends them into the pool and adds them to the rows.

The gem sends only the rows that changed. The pools only grow.

## Limits

- The gem makes no impostors, so `impostor_distance` is always 0. The Impostors gem makes them.
- While the copy shader builds, in the first frames, the step gives no `MeshLods`.
- The levels share the vertices of the mesh. The gem does not reorder the vertices for the coarse levels, as the
  scene owns the vertex pool.
