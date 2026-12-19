# LevelsOfDetail

The gem makes the levels of detail of each mesh of the world, and keeps them on the GPU for the culling. It uses
[meshoptimizer](https://github.com/zeux/meshoptimizer) `v1.3`, which the build gets and builds from source.

## What it gives

The step `IRender<GpuWorld, MeshLods>` runs once a frame with Core's world on the GPU. It gives a
`MeshLods` record (`MeshLods.cs` of `GpuCulling`):

- `Levels` holds 8 `GpuMeshLod` rows for each mesh of `GpuWorld.MeshList`, by the index of the mesh, then the level.
- `Indices` holds the indices of each level of each mesh, level 0 too. The indices are into the vertices of their
  mesh and its extra vertices. Draw them with the vertex offset of the mesh.

The `Renderer` also implements Core's `IExtraVertices`. It gives the vertices of the grown parts of the pruned levels,
and Core puts them after each mesh's own vertices in the world's pool (`WorldMesh.ExtraVertexCount`).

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
4. A mesh that shares a vertex position with another mesh of its model is joined to it, as the meshes of a terrain
   gem's section are. A free border lets joined meshes crack apart, so a joined mesh keeps its border
   (`meshopt_SimplifyLockBorder`). Each level of a joined mesh must keep each edge of its border. A level that does
   not stops the chain, and the log gives an error.
5. The chain stops at 8 levels, or when a step keeps more than 80% of the level before.
6. A mesh of many small parts, such as needles or leaves, goes on by stochastic pruning where the chain stopped (Cook
   et al. 2007, "Stochastic pruning"):
   - A part is a set of triangles that share positions. A part whose radius is at most 5% of the mesh's radius is
     small. A mesh needs 256 small parts or more.
   - Each pruned level keeps half the small parts of the level before, in a fixed random order, so each level keeps
     the parts of the level after it. The large parts, such as branches, stay in each level.
   - Each small part that stays grows about its centre by the square root of the area lost, so that the small parts
     cover the same area. The grown copies are the mesh's extra vertices.
   - There are 4 pruned levels at most: the last keeps 1/16 of the small parts.
   - The error of a pruned level is the error of the level that the pruning starts from, plus the radius of the
     largest small part, grown.
   - A level whose extra vertices are not in the world's pool is not used, because it would draw the vertices of
     another mesh.
7. The error of a level is the sum of the errors of the steps to it, because each level is made from the level
   before. `meshopt_simplifyScale` turns it into the metres of the mesh.
8. When a mesh comes into the world, the compute pass `Copy level 0` copies its indices from the world's index pool
   into the pool of the gem. Its shader is `LevelsOfDetail/CopyIndices.slang`. The mesh then has one level in the same
   frame.
9. When the levels of its model load, the gem sends them into the pool and adds them to the rows.
10. When a mesh leaves the world, the gem gives its levels back to the pool. The next mesh takes the first free range
   that is large enough.

The gem sends only the rows that changed. It compares the version of each mesh of the world when
`GpuWorld.MeshesVersion` changes, so it also sees a different mesh at the index of a mesh that left.

## Coarse models

The gem also registers `CoarseGenerator`, the generator of Core's `CoarseModels.Tag` (`coarse`). For a model whose
`.meta` has the tag, `Assets.GetGenerated(model, "coarse", CoarseModels.GetName(error))` gives its coarse model:

- For each mesh, the coarsest level whose error is no more than `error` metres, or the mesh itself.
- Only the vertices that the level uses. So a far model, such as a far terrain section, takes less memory.
- A pruned level is not used, because its grown parts have vertices of their own.

A coarse model is a model, so the preprocessor makes its levels too, from the coarse mesh. A joined mesh keeps its
border in each level, so a coarse model meets its neighbours at full detail, with no crack.

## Limits

- While the copy shader builds, in the first frames, the step gives no `MeshLods`.
- The levels share the vertices of the mesh. The gem does not reorder the vertices for the coarse levels, as the
  world owns the vertex pool. A coarse model has only the vertices of its level.
- The error of a coarse model's own levels is measured from the coarse mesh, not from the model. So the culling can
  pick a level of a coarse model up to the coarse model's error coarser than the name gives.
