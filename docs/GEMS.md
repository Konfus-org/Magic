# Gems

A gem is a plugin: a part of the engine that a project adds or replaces. A project runs a gem when its `.magic` file
lists the name of the gem. The entry point of a gem is its one class that implements `IGem`. To make a gem, use the
gem template ([Templates](TOOLS.md#templates)).

## Gems that use other gems

A gem can use the types of another gem:

1. In the csproj of your gem, reference the project of the other gem with `Private="false"`, as you do for Core.
2. List both gems in the `.magic` file of the project.

With `Private="false"`, the build does not copy the assembly of the other gem next to yours, so the two gems share
one copy of its types. If the project does not list the other gem, Magic does not make your gem, and the log names
the other gem.

## A project's code is a gem

A project's own code is the csproj next to its `.magic` file, and it is a gem. Magic makes it after the gems that
the `.magic` file lists. A build of the code restarts the run with the new build. Do not list the project's code in
the `.magic` file. The code has no `Resources/` folder: its assets are the files of the project's folder.

## Console commands

A gem adds to Magic's console what only that gem knows. Put an attribute on a method of the entry point of the gem,
or of one of its parts:

```csharp
[ConsoleCommand("render-doc", "Captures the next frames with RenderDoc")]
public void Capture([Option("--frames", "How many frames in a row the capture holds")] int frames = 1)

[ConsoleQuery("gpu", "Prints the GPU that draws")]
internal JsonObject Describe()
```

- Each parameter is an argument of the command, and a parameter with `[Option]` is an option.
- A parameter of the type `IProgress<LoadProgress>` gets the progress of the command. Pass it to each load that the
  command starts, and the terminal shows it.
- A command that returns a task completes only after its work ends. The CLI waits before it runs the next command.
- `[ConsoleQuery]` lets a tool read values as JSON, through `query` ([Queries](CLI.md#queries)).
- Give a command a name that no other has. The first that Magic adds keeps the name.

To let `set` and `query` reach the properties of a part, have the part implement `ISettings` and give it a
`[Category]`. The values of such a part are not saved. A value that the user keeps is a setting, in a settings class
that the gem takes in its constructor.

## Native libraries

A gem can call a C library. Declare the library as a `NativeLibrary` item in the csproj of the gem. The build gets
the library, builds it and generates its C# API. `Directory.Build.targets` documents the item. To make a new gem
with the item, use the `--native` option of the gem template
([A gem that calls a C library](TOOLS.md#a-gem-that-calls-a-c-library)).

- All the checkouts on a machine share the built libraries. `MagicNativeLibs` moves them, and `MagicNativeCores`
  limits the cores that their build uses.
- The generator reads the headers with the C headers of the machine. Call only what each platform declares.
- The API has the names of the C library. Nothing is wrapped.
- If more than one gem calls a library, put the library in a project of its own. The gems reference that project,
  and no `.magic` file lists it.
- To leave out a declaration, list it in the `Unbound` metadata of the item, with a comment that tells why.

## Bundled gems

The debug gems are in [Debugging](DEBUGGING.md), and the rendering gems are in [Rendering](RENDERING.md). Each
section below says what a user of the gem must know. The settings of a gem are in its settings class, and `query`
lists them.

### ArchEcs

The entity world. Provides `IEcs`.

- Change the world only on the game thread. On other threads, a change throws.
- A use of a dead entity, or a structural change inside a query loop, throws.

### CSharpScripting

Runs the C# scripts of the entities. To write a script:

1. In the csproj of the code that holds the script, reference the project of this gem with `Private="false"`.
2. Write a class that implements `IBehavior`, or `ISystem` for work over many entities. Give the file the name of
   the class.
3. Give the file a `.meta` file with an id and `"type": "Script"`.
4. Give an entity the script in its `ScriptContainer`. Write the values of the script beside its id. The gem sets
   each one on the public settable property of that name.

- Each entity gets its own copy of each script. The constructor gets the entity and the services: only keep them
  there, and do the first work in `Start`.
- A behaviour far from each camera updates less often. One on an entity tagged `global`, or with no `Transform`,
  updates each frame.
- If a script cannot start, or a hook throws, the error goes to the log and the script leaves the entity.
- A save holds the values and the fields of each copy, but not what a copy gets when it is made: its entity, a
  service, a delegate, a task or a disposable. A copy from a save gets `Resume` in place of `Start`. Make there what
  the save does not hold, such as a subscription to an event.

### DomainImporter

Reads `.domain` files into domains. Provides `IAssetImporter<Domain>`.

- A domain is a folder with its `.domain` file and its prefabs. `{}` is a full file.
- Each `.chunk` file is a chunk. Its name is `x_y_z`, the place of the chunk counted in chunks, and its positions
  are relative to the corner of the chunk.
- Each `.global` file is at the origin of the domain. A `.prefab` file in the folder is not placed.

### PrefabImporter

Reads and writes `.prefab`, `.chunk` and `.global` files. Provides `IAssetImporter<Prefab>` and
`IAssetExporter<Prefab>`.

- A file is `{ "entities": [ ... ] }`. Each entity has a name, tags, components and the entities under it. An entity
  can name a prefab, whose parts then go under it.
- A component with no type in the code, or with values that do not fit, logs an error. The entity goes without it.
- If a prefab that a file names does not load, the file fails.

### SaveFiles

Writes the saves of the game as files, and reads them. Provides `ISaveSerializer`, and adds `save` and `load` to the
console.

- A save is the open domains and what the world changed in them: only the components that differ from what the
  files of the domains make.
- Without this gem, a restart of the run keeps no world state.
- A change of the format is a new version. Old saves do not load.

### ErrorReport

Writes an error report: one zip that holds what a person needs to see a fault again. It adds `report` to the
console.

### AssimpModelImporter

Reads FBX, glTF and OBJ files into models. Provides `IAssetImporter<Model>`.

- The frame of the engine is left-handed, with +Y up and one metre for each unit. Triangles are clockwise when seen
  from outside.
- The model has one mesh for each material slot, in the order that the file first uses its materials.
- A mesh with no texture coordinates gets them from above, so a material tiles over it.
- The `origin` in the `.meta` file is the point that the importer moves to the origin of the model.

### RenderDoc

Captures frames with RenderDoc, through the console command `render-doc`
([RenderDoc capture](DEBUGGING.md#renderdoc-capture)).

### SdlPlatform

Gives the window, the clipboard and the input, through [SDL3](https://github.com/libsdl-org/SDL). Provides `IWindow`,
`IClipboard` and `IInput`. A gem that needs SDL references the SDL bindings project.

- Keys are physical keys, the same on each keyboard layout. Typed text follows the layout.
- Use the members of the window and the clipboard only on the game thread. On other threads, a set throws.
- Without a window, the gem needs no display, and only gamepads give input.

### SdlTextureImporter

Reads PNG, JPEG, TGA, BMP, SVG and ICO files into textures, and writes a PNG. Provides `IAssetImporter<Texture>` and
`IAssetExporter<Texture>`.

- The usage in the `.meta` file sets sRGB for colour, or linear for a normal map or a mask.
- A `.meta` file with `isCompressed` off keeps plain pixels, for an image that the CPU reads. The image of a window
  icon must have it off.

### SlangShaderCompiler

Compiles Slang entry points for the GPU provider. Provides `IShaderCompiler`. How a module gets its name is in
[Shaders](SHADERS.md#modules).

- A change to a module compiles again each entry point that imports it. A shader that did not change compiles
  nothing.
- Warnings are errors. Matrices are row-major.
- Each compiler has its own thread. Do not call Slang for a session on another thread: Slang keeps data about the
  session in each thread.
- The gem sets `MIMALLOC_PURGE_DELAY` to 0 before Slang loads, so the memory of the stopped compilers goes back to
  the system at once. A value that the user set stays.

### Terrain

Cuts a terrain model into sections, and gives each terrain entity its section.

- Tag the model in its `.meta`: `"tags": ["terrain"]`. The frame of the model is the frame of the domain.
- Put a terrain entity in the `.chunk` file at the corner of each section that holds terrain. It has a `Transform`,
  a `Renderer` with the materials and no model, the tag `static`, and a `Terrain` that names the model.
- The first load of a section cuts it and caches it. A change to the model or its `.meta` makes the sections again.
- The sections share their borders at each level of detail, so two sections at different levels do not crack apart.
- Core packs the positions of each mesh on a grid of its own. So the gem moves each vertex on the border of a tile to
  a grid that the grid of each mesh holds, at most a few centimetres: two meshes then draw the vertex at one place.
  The size of a section must be a whole number of metres for that.

### VulkanGraphics

The GPU through Vulkan 1.3. Provides `IGraphicsApi`, which only Core calls: a gem asks the render graph for its
resources. In the `.magic` file of a project, list it after the gems that provide the window and the shader
compiler.

- The gem uses the fastest GPU that has Vulkan 1.3 and can show the window. The log names the GPU.
- Headless, there is no window image, and all the other features work. Without a GPU, the gem uses a software
  device.
- The memory gauges count the blocks of memory that the gem holds, with their free space. Thus they can be more than
  the bytes of the resources, which `query vram` prints by name.
