# Gems

A gem is a plugin: a part of the engine that a project adds or replaces. A project runs a gem when its `.magic` file
lists the name of the gem. A gem has a `public static class Registration` with `Register(GemRegistration gem)`, which
says what the gem gives. The build writes the code that calls it, so a gem cannot forget it or get it wrong. A gem
keeps its state for one run in parts, which it makes with `gem.Provides(...)`. A gem that gives only data, such as
settings or scripts, has no part. To make a gem, use the gem template ([Templates](TOOLS.md#templates)).

A published game links its gems into one program, which cannot search them. So Magic finds nothing in a gem by
reflection: a part that `Register` does not name stays inside the gem.

## What a gem gives

`Register` is in `Registration.cs`, in the namespace of the folder of the gem. Each call on `gem` names one thing:

| Call | Gives |
| --- | --- |
| `Provides<T>` | A part, made from what it takes: `services.Get<T>()`, or `services.Find<T>()` if optional |
| `Update`, `FixedUpdate`, `LateUpdate` | A hook, which runs each frame on the game thread |
| `Render` | A render feature, which runs on the render thread ([Rendering](RENDERING.md#features)) |
| `Settings`, `Component`, `Asset<T>`, `Script`, `Json` | Data, which needs no part |
| `Command`, `DebugView` | A CLI command, a debug view |

- **Parts.** Core makes a part one time, after the parts that it takes, and disposes the parts in the reverse order
  at the end of the run. Provide a part as its class, and also as an interface when Core or another gem uses it
  through one. Parts that share native state take one shared part from the services. A gem that keeps nothing gives
  a static method to a hook, and has no part.
- **What a part is.** Core also uses a part for the interfaces that it implements: it reads or writes assets, takes
  the lines of the log, or hooks into a save or a change of the world. Such a part needs no other call.
- **Hooks.** `Update`, `FixedUpdate` and `LateUpdate` run in that order. The hooks of one kind run over the gems in
  the order that the project lists them, and in a gem in the order of its calls. A gem that throws in one of them is
  logged and leaves those hooks ([Failures](DEBUGGING.md#failures)).
- **Messages.** Gems talk through message structs. Each message is an `IEvent`. Publish one from any thread, and each
  gem reads it in the next frame from `frame.Events`, in the order of the gems. If a gem sets `IsHandled` on one, the
  gems after it do not get it.
- **A changed world.** A domain loads and unloads while the game runs. A gem that keeps something for each entity
  compares what it holds with the entities each frame: it adds what came and drops what went.
- **A restart.** What a run makes is new for that run. A restart keeps only the world and the settings of the gems.

## The JSON types of a gem

Magic reads and writes JSON only through the code that .NET generates for each type at build time. So a gem that has its
own settings, components or assets, or that reads its own files as JSON, has one `JsonSerializerContext`, named
`JsonTypes`. List each such type in it with `[JsonSerializable]`. A call that takes one of these types, such as
`Settings` or `Component`, adds the context itself. A gem declares an asset type of its own with `Asset<T>()`. When
the gem's files hold a type that no such call names, name the context in `Register` with
`gem.Json(JsonTypes.Default)`. A type that no context lists fails when Magic reads or writes it.

A part that reads or writes JSON takes the `JsonFormat` of the run from the services, with
`services.Get<JsonFormat>()`. Magic makes it one time for each run, from the contexts of Core and of each gem that
the run has, so a run does not know the types of a gem of another run. Do not keep it after the run ends.

A part that finds a component type by its id, or by its struct, takes the `ComponentTypes` of the run the same
way.

A component is an asset, as a script is. Put the file of its struct in `Resources/Components` of the gem, with the
name of the struct, and give the file a `.meta` with an id and `"type": "Component"`. A file names the component by
that id, so the struct can get a new name with its file. A component with no such file logs an error when the run
starts, and no file can hold it.

A part that logs takes the `Log` the same way. The `App` makes it one time for the process, so its lines and its
counts of errors go on after a restart. A part that is an `ILogSink` gets each line, with the lines from before it
was made.

A tag is only the hash of its name. A part that reads tags from a file, or tags entities in code, makes each one with
`Add` of the run's `TagNames`, so that `query domain` can write the name.

A `Renderer` holds only the number of its materials, and a `ScriptContainer` the numbers of the values of its
scripts. The run holds the materials and the values, in `world.MaterialSets` and `world.ScriptValueSets`. So only the
format of the same run reads and writes such a component.

## Generated assets

A gem can make assets from the assets of a project. It provides a part that is an `IAssetGenerator<T, TMade>`:

- **For each asset of a type,** such as the levels of detail of a model: the generator has no tag. It runs when the
  asset is imported, so `bake` runs each generator on each asset. The gem loads what it made with
  `Assets.GetGenerated(source)`.
- **For the assets that a user marks,** such as the sections of a terrain: the generator has a tag, and makes its
  assets from each asset whose `.meta` has that tag, as in `"tags": ["terrain"]`. `Assets.GetGenerated` gives the
  handle of one by its source, the tag and a name. Other things can refer to it.
- A generated asset loads, is cached and is let go as each other asset. It has the tags of its source, so it can be
  the source of another one.
- When two gems share generated assets, Core holds the tag and the form of the name, so that neither gem knows the
  other.

## Gems that use other gems

A gem can use the types of another gem:

1. In the csproj of your gem, reference the project of the other gem with `Private="false"`, as you do for Core.
2. List both gems in the `.magic` file of the project.

With `Private="false"`, the build does not copy the assembly of the other gem next to yours, so the two gems share
one copy of its types. If the project does not list the other gem, Magic loads it with your gem, before it.

A gem can need another gem without its types. Reference the other gem with `ReferenceOutputAssembly="false"` and
`Private="false"`. The build writes the name into your gem, so the other gem loads with it.

A gem throws when a part that it needs is not there. A gem stays replaceable only for the gems that use it through
the interfaces of Core alone.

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
  WorldPersistence gem. Give a command a name that no other has: the first that Magic adds keeps the name.

To let `set` and `query` reach the properties of a part, name the part in `Register` with
`gem.Settings(static services => services.Get<Part>(), JsonTypes.Default.Part, "Category")`. The values of such a part
are not saved. A value that the user keeps is a setting, in a settings class, that `Register` provides with
`gem.Settings(JsonTypes.Default.GemSettings, "Category")`.

- The settings class is a `sealed class` with settable properties, and a default and a doc comment for each property.
- `[Restart]` marks a property that the gem reads only when it is made. `[NotSaved]` marks one that the settings file
  does not keep.
- A part takes the settings in its constructor, and Core changes a member on that same object. So a part reads the
  value of now, and needs no event for a change.
- Game code takes the settings class of the gem from the services, and sets its properties.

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
- Write a binding by hand only where the generator cannot, and say so in the section of the gem below.
- The gem that declares a library ships its binary under `runtimes/<rid>/native/`.

## Bundled gems

The debug gems are in [Debugging](DEBUGGING.md), and the rendering gems are in [Rendering](RENDERING.md). Each
section below says what a user of the gem must know. The settings of a gem are in its settings class, and `query`
lists them.

### ArchEcs

The entity world. Provides `IEcs`.

- Change the world only on the game thread. On other threads, a change throws.
- A use of a dead entity, or a structural change inside a query loop, throws.
- Work over many entities is a system: a function over chunks that a gem calls from a hook. It reads through
  `IEcs.Query` and writes through `IEcs.Mutate`.

### AssetWatcher

Reloads an asset when its file changes on disk, while Magic runs. It is for development: without it, Core watches no
folder, and a changed file loads at the next restart.

- It reads the changes after the files are left alone for a short time, so a save or a copy of many files reads once.
- The entities of an open domain, the entities that the game spawned from a domain and the player take what changes in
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

Makes the copies of the C# scripts of the entities, and runs them. Provides `IAssetImporter<Script>`. To write a
script:

1. Write a class that implements `IBehavior`, or `ISystem` for work over many entities. Give the file the name of the
   class.
2. In the `Registration.Register` of the code that holds it, declare the class with `gem.Script<T>()`. A published game
   cannot find a class by its name. A class that takes parts or settings in its constructor needs a function that
   makes it: `gem.Script(static services => new DayCycle(services.Get<Day>()))`.
3. Add the class to the `[JsonSerializable]` list of its assembly, so a save and a domain file can hold its values.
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

How the gem runs the copies:

- It starts a copy when an entity gets a script, gives it the values that change, and stops it when the script or the
  entity goes, and when the run ends.
- When the file of a script changes, new copies take the place of its copies and keep their values.
- A behavior far from each camera updates less often. One on an entity tagged `global`, or with no `Transform`,
  updates each frame.
- If a script cannot start, or a hook throws, the error goes to the log one time and the script stays idle on its
  entity. It starts again when its file or its values change, or after a `restart` with repaired code. A script that
  no gem makes copies of goes to the log one time.
- A save holds the values of each copy.

### DomainImporter

Reads `.domain` files. Provides `IAssetImporter<Domain>`.

- A domain is a bundle of entities, such as a tree, a house or a level. The world loads it at a place and unloads
  it as one, or spawns a copy of it. Its positions start at the place where it is put.
- A file is `{ "entities": [ ... ] }`. Each entity has a name, tags, components and the entities under it. An entity
  can name a domain with `"domain": { "id": N }`. The parts of that domain then go under it.
- A component is `{ "id": 7018, "values": { ... } }`: the id from the `.meta` of the component, and its values.
- A component with no type in the code, or with values that do not fit, logs an error. The entity goes without it.
- If a domain that a file names does not load, the file fails.

### WorldPersistence

Saves the world to bytes and puts it back. Provides `IWorldPersistence`, which `World.Save` and `World.RestoreAsync`
use, and adds the CLI commands `save` and `load`.

- A save is the loaded domains, each with its position and what the world changed in it: only the components that
  differ from what the file of the domain makes. An entity of no domain is in the save with all its components.
- If a domain of a save does not load, a load of the save logs an error and goes without it.
- Without this gem, a restart of the run keeps no world state.
- A component with no type in the code, or with values that do not fit, logs an error. The entity goes without it, so
  a change of the code does not cost the rest of the world.
- A change of the format is a new version. Old saves do not load.

### WorldStreaming

Loads the domains of the open realm that a camera is near or sees, and unloads the ones that it left.

- A `.realm` file lists the domains of a world. A domain with `bounds` streams. A domain without bounds is loaded
  while the realm is open, and the gem does not touch it.
- The positions of a domain start at the `min` of its bounds.
- A domain loads when a camera is nearer to its bounds than `World.Streaming.Distance`, or when a camera sees its
  bounds and is nearer to them than `World.Streaming.SeenDistance`. A camera sees as far as its `far`.
- `World.IsLoading` is true while a realm opens or a save is put back. A domain that streams in does not count.
- Only a camera that draws into the window counts.
- A domain unloads when no camera was near it or saw it for `World.Streaming.UnloadSec`.
- A change of the entities of a domain is lost when the domain unloads.
- The gem starts one load in each frame, the nearest domain first.
- A project that does not list the gem loads no domain with bounds. Its scripts can load them with
  `World.LoadAsync`.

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
[SDL3](https://github.com/libsdl-org/SDL). Provides `IWindow`, `IClipboard`, `IInput`, `IOsEvents` and `IOsShell`. A
gem that needs SDL references the SDL bindings project.

- The platform thread is the first thread of the process. The gem gets the events of the OS on it, and gives the
  game thread the input from them as data.
- Keys are physical keys, the same on each keyboard layout. Typed text follows the layout.
- Use the members of the window and the clipboard only on the game thread. On other threads, a set throws.
- Without a window, the gem needs no display, and only gamepads give input.
- The bindings to the system libraries `kernel32` and `libproc` are written by hand. .NET and SDL do not give the memory
  that only this process holds, or the real place of a file for Explorer.

### SdlTextureImporter

Reads PNG, JPEG, TGA, BMP, SVG and ICO files into textures. Provides `IAssetImporter<Texture>`.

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

### Landscape

Cuts a terrain model into sections, and gives each terrain entity its section.

- Tag the model in its `.meta`: `"tags": ["terrain"]`. The frame of the model is the frame of the domain.
- Put a terrain entity at the corner of each section that holds terrain. It has a `Transform`, a `Renderer` with
  the materials and no model, the tag `static`, and a `Terrain` that names the model and the size of the section.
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
