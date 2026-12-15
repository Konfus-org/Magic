# LevelsOfDetail

The gem makes the levels of detail of each mesh of the world, and keeps them on the GPU for the culling. It uses
[meshoptimizer](https://github.com/zeux/meshoptimizer) `v1.3`, which the build gets and builds from source.

## What it gives

The step `IRender<GpuWorld, MeshLods>` runs once a frame with Core's world on the GPU. It gives a
`MeshLods` record (`MeshLods.cs` of `GpuCulling`):

- `Levels` holds 8 `GpuMeshLod` rows for each mesh of `GpuWorld.MeshList`, by the index of the mesh, then the level.
- `Indices` holds the indices of each level of each mesh, level 0 too. The indices are into the vertices of their
  mesh. Draw them with the vertex offset of the mesh.

A row is 16 bytes, so a mesh has 128 bytes. Its Slang twin is `GpuMeshLod` in `GpuCulling/MeshLods.slang`:

| Field | Meaning |
| --- | --- |
| `first_index`, `index_count` | The indices of the level in `Indices`. |
| `error` | The error of the level. |
| `level_count` | In the row of level 0: the levels that the mesh uses, 1 to 8. In the other rows: 0. |

Level 0 is the mesh itself, with an error of 0. Each level after it has about half the indices of the level before.
The error of a level is how far its surface can be from the mesh, in the metres of the mesh, before the transform of
the instance. Scale it by the instance's transform before you compare it with a size on the screen.

## How it makes the levels

```mermaid
flowchart LR
    A[Model loads] --> B[LevelsPreprocessor on a worker]
    B --> C[Cache, by the version of the model]
    D[Mesh comes into the world] --> E[Pass copies level 0 from the world's pool]
    C --> F[Levels go into the pool in a later frame]
    E --> G[Row of the mesh]
    F --> G
```

1. The gem registers `LevelsPreprocessor` with `Assets`. It runs on each model that loads, on a worker, and the
   asset cache keeps its result under the version of the model.
2. For each mesh, the preprocessor calls `meshopt_simplify` on the level before, with a target of half its indices
   and no error limit. The border of the mesh is free, so each leaf of a tree is made from fewer triangles. It
   optimises each level for the vertex cache (`meshopt_optimizeVertexCache`).
3. A level must keep 90% of the area of the mesh's triangles. A level with less has lost or shrunk its leaves, and
   the tree looks thin, so the chain stops before it (Cook et al., "Stochastic Simplification of Aggregate Detail",
   SIGGRAPH 2007: a level of many small parts must keep the area that they cover).
4. A mesh that shares a vertex position with another mesh of its model is joined to it, as the tiles of the MeshTiles
   gem are. A free border lets joined meshes crack apart, so a joined mesh keeps its border
   (`meshopt_SimplifyLockBorder`). Each level of a joined mesh must keep each edge of its border. A level that does
   not stops the chain, and the log gives an error.
5. The chain stops at 8 levels, or when a step keeps more than 80% of the level before.
6. The error of a level is the sum of the errors of the steps to it, because each level is made from the level
   before. `meshopt_simplifyScale` turns it into the metres of the mesh.
7. When a mesh comes into the world, the compute pass `Copy level 0` copies its indices from the world's index pool
   into the pool of the gem. Its shader is `LevelsOfDetail/CopyIndices.slang`. The mesh then has one level in the same
   frame.
8. When the levels of its model load, the gem sends them into the pool and adds them to the rows.
9. When a mesh leaves the world, the gem gives its levels back to the pool. The next mesh takes the first free range
   that is large enough.

The gem sends only the rows that changed. It compares the version of each mesh of the world when
`GpuWorld.MeshesVersion` changes, so it also sees a different mesh at the index of a mesh that left.

## Limits

- While the copy shader builds, in the first frames, the step gives no `MeshLods`.
- The levels share the vertices of the mesh. The gem does not reorder the vertices for the coarse levels, as the
  world owns the vertex pool.
