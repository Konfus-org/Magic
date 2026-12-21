# Magic domain, a Blender add-on

Reads a domain of a Magic project into Blender, and writes it back. A person lays out a scene with it, and the
reference renders of the visual tests build their scene with it
([Reference views](../../docs/DEBUGGING.md#reference-views)).

## Install

From the root of the repository, build the extension with your `blender.exe`. The output folder must exist:

```powershell
& '<blender.exe>' --command extension build --source-dir tools/Blender/magic_domain --output-dir <folder>
```

Then use Edit > Preferences > Get Extensions > Install from Disk with that zip. A script needs no install: put
`tools/Blender` on the path and import the package `magic_domain`.

## The Magic program

The add-on asks Magic for what only Magic knows: the component types, the light of the domain, and the `.meta` of
each file that the export writes. It starts Magic with no window and builds nothing, so build Magic first. The
program is the first of these that is set:

1. The option of a script, such as `--magic`.
2. Edit > Preferences > Add-ons > Magic Domain > Magic Executable.
3. The `MAGIC_EXE` environment variable.

The add-on keeps the answers of Magic, and the mesh of each model, in a cache under the cache folder of the engine.
You can delete the cache at any time.

## Import

File > Import > Magic (.magic). Pick the `.magic` file of the project and the domain. All of the domain comes in.

| Magic | Blender |
| --- | --- |
| A model | One mesh datablock, which each object that draws the model links |
| A material | One material, which each object that uses it links |
| A prefab | One collection, which an empty brings in at each place that uses it |
| A chunk of the world | One collection named for the chunk |
| An entity with a point, rect or directional light | One point, area or sun lamp |

- A scene keeps the record of one project and one domain: the domain that came in last. Import a second domain into
  a file of its own to write it back.
- The import writes no step of undo, because one step holds the whole file. Ctrl+Z after an import takes the domain
  away. Esc stops the import.
- To edit a prefab, change the objects in its collection under `MagicPrefabs`. Every instance follows, and the
  export writes the change one time, in the file of that prefab.
- The light of the domain is its own. Nothing is invented. A render script puts the light of one hour in its place
  with `set_hour`.
- A domain is kilometres wide, and a new Blender draws 1000 m. The dialog at the end of the import warns of this,
  and its button Use Recommended Settings sets the viewport for a large domain. The button changes nothing that a
  render or the export reads.

The Magic Domain panel, in the sidebar of the 3D viewport, hides the chunks that stand far away, so that the
viewport turns at speed. A render draws no object of a hidden chunk: press Show All before a render.

## A material in Blender

One material of Magic is one Blender material: a Principled BSDF with the values of the params, and an Image Texture
node for each map. The import and the export read one table, so the two directions give the same value.

- `emissive` is in watts for Blender and in nits for Magic.
- The ORM map goes through a Separate Color node: its green into Roughness and its blue into Metallic.
- Blender has two render methods for Magic's three transparencies. A dithered material keeps the one of opaque and
  masked that its file holds.
- The export packs one image in Roughness and one in Metallic into one ORM image.

## A rect light in Blender

One rect light of Magic is one area lamp of the shape Rectangle, with a Spread of 180 degrees. A lamp with a
different Spread is no rect light.

- The power in watts is pi times the intensity in candela, divided by 683. The radiance of the two is then the same,
  so the power does not change with the size or the scale.
- The +Z of the entity, along which the light shines, is the -Z of the lamp.
- A lamp that a person adds has no node for its reach. The export then writes no `range`, and Magic takes the reach
  from the intensity.

## Object Properties > Magic

The panel holds the components of the entity that the object stands for. Magic says which components there are, so
the panel shows the components of each loaded gem too.

- A value that Blender holds its own way, such as the place of the object, is not in the panel a second time.
- A vector stands in Magic's own axes, which are left-handed with Y up.
- A member whose type the panel has no field for stays as the JSON that the import read. The export writes it back
  as it was.
- The import makes a shadowless renderer or light cast no shadow in Blender. A later change of the field in the
  panel does not change this: change both, or import the domain again.

## Export

File > Export > Magic (.magic). The report says what it wrote and what it skipped.

- Each entity is written where its object stands now, in the file of the chunk that the place falls in.
- A copy of an object is a new entity, and an object that is gone is an entity that is gone.
- The engine writes each changed model, material and texture over its own file, which keeps its `.meta` and thus
  its id. A new one gets its `.meta` from Magic.
- A prefab that nothing changed is a copy of its file. A changed prefab or material is written again from its
  records, and the comments of that file are lost.

Each asset that the export cannot write stops at itself: its line of the report says which asset it is and why, and
the rest of the export goes on. The export does not write:

- A material with a node, or a value, that no material of Magic holds. The add-on bakes nothing.
- A Mapping node that moves, turns or scales the UVs of a map. Magic reads every map at the UVs of the mesh.
- A model whose file is not FBX, or is outside the project.
- A model whose mesh is no one set of points of that model: fewer materials, another order of the slots, or more
  than one mesh.
- An area lamp of the shape Disk or Ellipse, and a point, spot or sun lamp that a person added.
- A camera, the lamp of an hour and Blender's sky, or any other object of Blender that is no entity of Magic.
