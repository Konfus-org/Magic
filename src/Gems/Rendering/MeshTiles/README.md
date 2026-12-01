# MeshTiles

MeshTiles cuts each large static mesh into tiles on its domain's grid as the domain loads. The culling, the shadow
maps and the levels of detail then work on each tile by itself, so a view draws only the tiles that it sees. A
terrain that is one mesh of 2 million triangles becomes a few hundred meshes.

## Which meshes it cuts

- Only the meshes of an entity with the tag `static` (`Tag.Static`). Such an entity never moves, so its tiles can
  hold where it stands. Set the tag in the domain's prefab, as the Terrain entities of MountainCabin do.
- Only a mesh whose triangles fall in more than one tile. A small mesh stays whole.

## How it cuts

1. As the domain is read (`IHookIntoDomainLoading.OnDomainReadAsync`), the gem loads the model of each static
   entity and starts the cut on a worker.
2. Each triangle goes to the tile that holds its centre, along the world's x and z. A tile is the domain's chunk
   size over `TilesPerChunk`, 32 m by default.
3. The tiles join into the nodes of a quadtree over that grid. A node holds no more than 8192 triangles, unless it is
   one tile. The root starts on a chunk's corner, so a node as large as a chunk or larger lies on the chunk grid. A
   sparse part of the mesh becomes a few large tiles, and a dense part becomes many small ones.
4. Each node becomes a mesh with the vertices that its triangles use, and the material slot of its mesh.
5. The tiled model is registered in memory (`AssetManager.Register`), by its model and its transform. When the domain
   arrived, under the cover, each static entity gets it in place of its model.

A cut that loses a triangle keeps the mesh whole and logs an error.

The LevelsOfDetail gem makes the levels of each tile by itself. The tiles share the positions of their border, so
that gem keeps the border at each level (`meshopt_SimplifyLockBorder`, with no pruning) and checks it. Thus two tiles
at different levels do not crack apart. The tiled model's path holds the version of the mesh's model and of the cut,
so a change to either makes new levels.

## Settings

| Setting | Default | What it does |
| --- | --- | --- |
| `MeshTiles.TilesPerChunk` | 4 | The tiles along each side of a domain's chunk: 4 makes tiles of 32 m. |

## Limits

- The tiles follow the entity's own transform. For an entity under a parent, that is the parent's frame, not the
  world's.
- Only the static entities of a loaded domain are cut. A static entity spawned later keeps its model whole.

## Saves and restarts

An entity that gets its tiles also gets a `TiledFrom` component, which holds the model that the tiles were cut from.
A save holds it beside the renderer's tiled model. The tiled model is registered in memory only, so when a save loads,
or the run restarts after a build, the gem cuts the `TiledFrom` model again. The cut gets the same id, and the load
waits for it before the renderer prepares its models.
