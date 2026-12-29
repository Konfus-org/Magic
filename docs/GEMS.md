# Gems

A gem is a plugin: a part of the engine that a project adds or replaces. A project runs a gem when its `.magic` file
lists the name of the gem. A gem has a `public static class Registration` with `Register(GemDescription gem)`, which
says what the gem gives. The build writes the code that calls it, so a gem cannot forget it or get it wrong. A gem
keeps its state for one run in parts, which it makes with `gem.Provides(...)`. A gem that gives only data, such as
settings or scripts, has no part. To make a gem, use the gem template ([Templates](TOOLS.md#templates)).

A published game links its gems into one program, which cannot search them. So Magic finds nothing in a gem by
reflection: a part that `Register` does not name stays inside the gem.

## The JSON types of a gem

Magic reads and writes JSON only through the code that .NET generates for each type at build time. So a gem that has its
own settings, components or assets, or that reads its own files as JSON, has one `JsonSerializerContext`, named
`JsonTypes`. List each such type in it with `[JsonSerializable]`. A call that takes one of these types, such as
`Settings` or `Component`, adds the context itself. When the gem's files hold a type that no such call names, name the
context in `Register` with `gem.Json(JsonTypes.Default)`. A type that no context lists fails when Magic reads or writes
it.

A part that reads or writes JSON takes the `JsonFormat` of the run from the services, with
`services.Get<JsonFormat>()`. Magic makes it one time for each run, from the contexts of Core and of each gem that
the run has, so a run does not know the types of a gem of another run. Do not keep it after the run ends.

A part that finds a component type by its name, or by its struct, takes the `ComponentTypes` of the run the same
way.

A part that logs takes the `Log` the same way. The `App` makes it one time for the process, so its lines and its counts
of errors go on after a restart. A part that is an `ILogSink` gets each line, with the lines from before it was made.

A tag is only the hash of its name. A part that reads tags from a file, or tags entities in code, makes each one with
`Add` of the run's `TagNames`, so that an export and `query domain` can write the name.

A `Renderer` holds only the number of its materials, and a `ScriptContainer` the numbers of the values of its
scripts. The run holds the materials and the values, in `world.MaterialSets` and `world.ScriptValueSets`. So only the
format of the same run reads and writes such a component.

## Gems that use other gems

A gem can use the types of another gem:

1. In the csproj of your gem, reference the project of the other gem with `Private="false"`, as you do for Core.
2. List both gems in the `.magic` file of the project.

With `Private="false"`, the build does not copy the assembly of the other gem next to yours, so the two gems share
one copy of its types. If the project does not list the other gem, Magic loads it with your gem, before it.

A gem can need another gem without its types, as CSharpScripting needs ScriptStreamer to run its copies. Reference the
other gem with `ReferenceOutputAssembly="false"` and `Private="false"`. The build writes the name into your gem, so
the other gem loads with it.

## A project's code is a gem

A project's own code is the csproj next to its `.magic` file, and it is a gem. Magic makes it after the gems that
the `.magic` file lists. A build of the code changes nothing in a run: `restart`, which an owner sends through
`console/run`, runs the project again on the new build. Do not list the project's code in
the `.magic` file. The code has no `Resources/` folder: its assets are the files of the project's folder.

The `.magic` file is the one list of the project's gems. The csproj names it with `MagicFile`, and its build builds
each gem that the file lists (`Directory.Build.targets`). So do not reference a listed gem in the csproj, unless the
code builds against its types. The code needs a `Registration` class only to give something, such as its scripts.

## CLI commands

Each run has the [CLI](CLI.md). A gem adds to it what only that gem knows. Make a `Command` in
`Register` with `gem.Command`, from the services or one of the gem's parts:

```csharp
gem.Provides(static services => new Captures(services.Get<App>()))
    .Command(static services => services.Get<Captures>().CreateCommand());
```

The part that does the work makes the command:

```csharp
internal Command CreateCommand()
{
    Parameter<int> frames = new("--frames", "How many frames it captures", 1);

    return new Command(
        "render-doc",
        "Captures the next frames with RenderDoc",
        arguments => Capture(arguments.Get(frames))
    )
    {
        Parameters = [frames],
    };
}
```

- The work gives a `Result`: `Command.Done`, an answer as a `JsonObject`, or a failure that says why. The CLI prints
  the answer, and logs the failure as an error.
- The work starts on the game thread. For work that takes longer than a frame, give the command a method that returns
  a task. The CLI waits for the task before it runs the next command.
- A parameter with a fallback is optional. A line gives a parameter by its position, or by its name when the name
  starts with `--`. A `bool` with such a name is a flag, and a `string[]` takes each word that follows.
- To show the progress of a load in the terminal, take `ITerminal` from the services, and pass its `Progress` to
  each load that the command starts.
- To let a tool read values, start the name with `query`, as in `query vram` ([Queries](CLI.md#queries)). Such a
  command also takes `--out`.
- A name of two words puts the command under the first word, so `save settings` of Core is under the `save` of the
  SaveFiles gem. Give a command a name that no other has: the first that Magic adds keeps the name.

To let `set` and `query` reach the properties of a part, name the part in `Register` with
`gem.Settings(static services => services.Get<Part>(), JsonTypes.Default.Part, "Category")`. The values of such a part
are not saved. A value that the user keeps is a setting, in a settings class, that `Register` provides with
`gem.Settings(JsonTypes.Default.GemSettings, "Category")`.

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

### AssetWatcher

Reloads an asset when its file changes on disk, while Magic runs. It is for development: without it, Core watches no
folder, and a changed file loads at the next restart.

- It reads the changes after the files are left alone for a short time, so a save or a copy of many files reads once.
- The entities of an open domain, the entities that the game spawned from a prefab and the player take what changes in
  their files. What the game changed in them stays.
- A gem or a tool that changes files without a watch gives the full paths to `Assets.Reload`.
- Each changed asset gets `AssetChanged`, also one that nothing on the CPU holds, such as a texture that only the GPU
  holds. The GPU loads its textures and materials again by id. A changed shader file compiles again the shaders
  that are made from it, also through an import. What is on the GPU stays in use until the new one is ready, and
  when the new one fails, so a shader with an error does not stop the picture.

### Bridge

Lets an editor such as Wizard host Magic, as Wizard's engine protocol v1 says
(`Wizard/docs/protocol/v1.md`). `tools/Wizard/engine.json` starts Magic for Wizard.

- It speaks only when `--owner` names the app that holds the standard input and output. Then the CLI reads no
  lines from the input and the results of commands go to the standard error, so the output holds only messages.
- It reads the owner's messages from the terminal, which the `App` reads for the whole process. A gem that read the
  input on a thread of its own would keep its code from unloading, and after a `restart` two readers would take
  turns.
- What the handshake gave is on `App.Owner`, so the Bridge of the run after a `restart` goes on from it, and sends
  its frames on the same pipe connection.
- `console/run` with `{"line": "..."}` enters a line in the terminal, as a typed line comes. Wizard sends
  `console/run` with `restart` after a build.
- It answers the handshake, sends the log as `log` notifications, and sends the picture of the window on the pixel
  pipe that the owner names. A frame that the owner has not read yet makes it skip the next frames, so the render
  loop never waits.
- At the owner's `exit`, the process ends at once, as `exit --now` does: the end of a run can wait longer than the
  owner allows for work that cannot stop, such as a shader compile, and it saves nothing. When the input ends, the
  run ends as usual.
- One task writes to the output, so an owner that reads slowly does not hold up Magic. An exit or a crash first waits
  a short time for the lines that are not written yet. A process that is killed loses them.

### CSharpScripting

Makes the copies of the C# scripts of the entities. Provides `IAssetImporter<Script>`. It needs ScriptStreamer, which
runs them. To write a script:

1. Write a class that implements `IBehavior`, or `ISystem` for work over many entities. Give the file the name of the
   class.
2. In the `Registration.Register` of the code that holds it, declare the class with `gem.Script<T>()`. A published game
   cannot find a class by its name. A class that takes parts or settings in its constructor needs a function that
   makes it: `gem.Script(static services => new DayCycle(services.Get<Day>()))`.
3. Add the class to the `[JsonSerializable]` list of its assembly, so a save and a prefab can hold its values.
4. Give the file a `.meta` file with an id and `"type": "Script"`.
5. Give an entity the script in its `ScriptContainer`. Write the values of the script beside its id. The gem sets
   each one on the public settable property of that name.

- Each entity gets its own copy. The constructor takes what the script needs, such as the log. A part that can be
  absent is null: use `services.Find<IDebugUI>()` in the declaration.
- Make a constructor with parameters `internal`. The JSON code that .NET generates reads the types of the parameters of
  a public constructor, and a part is no JSON. Magic makes no copy from JSON: it sets the values on a copy.
- `Start` gives the copy its entity and the world, after its values are set. Each frame hook of `IBehavior` gets
  them too, with the frame, so a copy does not keep them.
- Each private property marked `[JsonInclude]` is data of the copy's own, which a save keeps. A copy from a save gets
  `Start` too, after its values are set, so a first-time job checks that its data is not there yet.
- `Stop` undoes what `Start` made, such as a subscription to an event. It is also called when `Start` throws, so it
  must not assume that `Start` ended.

### ScriptStreamer

Runs the scripts of the entities, in each language that a gem reads. A language gem gives an importer of `Script`
for the files of its extension, and the script that it makes gives each copy.

- It starts a copy when an entity gets a script, gives it the values that change, and stops it when the script or the
  entity goes, and when the run ends.
- When the file of a script changes, new copies take the place of its copies and keep their values.
- A behavior far from each camera updates less often. One on an entity tagged `global`, or with no `Transform`,
  updates each frame.
- If a script cannot start, or a hook throws, the error goes to the log one time and the script stays idle on its
  entity. It starts again when its file or its values change, or after a `restart` with repaired code. A script that
  no gem makes copies of goes to the log one time.
- A save holds the values of each copy.

### DebuggerLog

Sends each line of the log to an attached debugger, such as the Output window of Visual Studio.

### FileLog

Writes the log of the process to `Logs/<start time>_<process id>.log` beside Magic.

- The file starts with the lines from before the gem was made: the log keeps the last lines, and a gem's sink gets
  the lines that it did not get yet.
- Each run of the process writes on in the same file, because the name comes from the start of the process.
- Without it, a run has no log file, and no `query log`. A crash file goes to `Crashes/` with or without it, and
  holds the id of the process, which is in the name of the log file.
- The ErrorReport gem needs it, so it loads with that gem.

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
  can name a prefab. The parts of the prefab then go under it.
- A component with no type in the code, or with values that do not fit, logs an error. The entity goes without it.
- If a prefab that a file names does not load, the file fails.

### SaveFiles

Writes the saves of the game as files, and reads them. Provides `ISaveSerializer`, and adds the CLI commands
`save` and `load`.

- A save is the open domains and what the world changed in them: only the components that differ from what the
  files of the domains make. For an entity that was spawned from a prefab, it is also the prefab and the place, so
  the entity follows the file of the prefab after a load too.
- If the prefab of an entity does not load, a load of the save logs an error and goes without the entity.
- Without this gem, a restart of the run keeps no world state.
- A component with no type in the code, or with values that do not fit, logs an error. The entity goes without it, so
  a change of the code does not cost the rest of the world.
- A change of the format is a new version. Old saves do not load.

### ErrorReport

Writes an error report: one zip that holds what a person needs to see a fault again. It adds the CLI command
`report`.

### AssimpModelImporter

Reads FBX, glTF and OBJ files into models. Provides `IAssetImporter<Model>`.

- The frame of the engine is left-handed, with +Y up and one metre for each unit. Triangles are clockwise when seen
  from outside.
- The model has one mesh for each material slot, in the order that the file first uses its materials.
- A mesh with no texture coordinates gets them from above, so a material tiles over it.
- The `origin` in the `.meta` file is the point that the importer moves to the origin of the model.

### RenderDoc

Captures frames with RenderDoc, through the CLI command `render-doc`
([RenderDoc capture](DEBUGGING.md#renderdoc-capture)).

### SdlPlatform

Gives the window, the clipboard, the input and the events of the OS, through
[SDL3](https://github.com/libsdl-org/SDL). Provides `IWindow`, `IClipboard`, `IInput`, `IOsEvents` and `IOsShell`. A gem that needs
SDL references the SDL bindings project.

- Keys are physical keys, the same on each keyboard layout. Typed text follows the layout.
- Use the members of the window and the clipboard only on the game thread. On other threads, a set throws.
- Without a window, the gem needs no display, and only gamepads give input.
- The bindings to the system libraries `kernel32` and `libproc` are written by hand. .NET and SDL do not give the memory
  that only this process holds, or the real place of a file for Explorer.

### SdlTextureImporter

Reads PNG, JPEG, TGA, BMP, SVG and ICO files into textures, and writes a PNG. Provides `IAssetImporter<Texture>` and
`IAssetExporter<Texture>`.

- The usage in the `.meta` file sets sRGB for color, or linear for a normal map or a mask.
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
resources.

- The gem uses the fastest GPU that has Vulkan 1.3 and can show the window. The log names the GPU.
- Headless, there is no window image, and all the other features work. Without a GPU, the gem uses a software
  device.
- The memory gauges count the blocks of memory that the gem holds, with their free space. Thus they can be more than
  the bytes of the resources, which `query vram` prints by name.
