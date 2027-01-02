# Plan: make Magic simpler

This file holds the plan, the state and the queue of the effort on the root branch `refactor/simplify-magic`. It is
here so that a session on another machine can go on with the work. Delete it in the finish step.

## Goal

The owner finds the code hard to read line by line: it reads as hacked together, not as written with care. Each
area gets a line by line rewrite. The behaviour stays. The code and the architecture can go.

Behaviour is what a user, a game or a tool sees: the picture, the commands and their output, the settings, the file
formats, hot reload and `restart`, and the speed.

## The owner's rules

- No wasted line. Each line has an obvious purpose. A line that can be simpler is made simpler.
- Things are in an obvious order, in purposeful chunks, with a linear flow that is easy to debug.
- Fluent first. Initialization and setup are grouped in the constructor: the constructor is the whole init.
- MG0001 sets the order of the kinds of members. Inside a kind, the order is for the reader.
- XML docs only on public API. For other members, keep the reason as a short `//` comment and delete the rest.
- One `App`, the root. The registrations (`Register(GemDescription)` with `Provides`) and the services stay.
- A seam stays a gem behind a Core interface. The ECS is a gem. `World.Entities` is the ECS of the world.
- Three threads. The rendering gems stay separate. `DeferredRendering` keeps its name.
- A context holds only things, not behaviour. No flags or callbacks that are passed around.
- A part takes what it needs by name. No hidden dependencies.
- No static state. A gem of a run carries nothing from the run before.
- A part has few entry points. Screenshot logic does not leak into other parts.
- A recorded value is a meter. A command computes on demand. `query` works for any data.
- One class for each command, in one central registry.
- The engine only consumes assets. It does not export them.
- No edge case until a case needs it. A new package needs the owner's yes.
- Clarity before fewer lines.
- Consistency is very important: the same pattern has the same names in the entire codebase.

## How the work goes

1. Read all of an area. Write a short note: what it does, how it reads, what has no user.
2. Rewrite what does not read well. Ask the owner only for a changed behaviour, a removed feature, a public API or
   a new package.
3. Run `tools/Scripts/Format.ps1`, `tools/Scripts/Validate.ps1 -Only Build`, the test projects of the area, and a
   headless run of the samples. A rendering area also needs before and after pictures for the owner.
4. Commit on the root branch.
5. Open `plannotator review --diff-type last-commit --json`. `approved` means go on. `annotated` means: give a
   verdict for each note with evidence, and change no code until the owner answers.

The owner pushes. One merge comes at the end, with the finish skill, when the owner says "finish".

## State

Part 1 (the root) and part 2 (the cuts) are done. Part 3 (each area line by line) is at slice 17.

| Commit | What |
| --- | --- |
| `04e9d05a` | Seven small folders of Core, from `Utils` to `Scripting` |
| `dec8b56b` | `Setting` and `Files` |
| `2c1a2810` | `Debugging` and `Gem`, and `Subscription.None` |
| `dc26f433` | `Gems` is `GemServices`, `StartedGems` and `FrameHooks`, with `App.Render` and `TypeRegistry<T>` |
| `51bbce08`, `3ab339a` | One `LoadedGem`, no static registration. Approved |
| `cb4f9e9`, `a461e9d` | `JsonFormat.Core` is gone: `App` makes Core's format and gives it by name. Approved |
| `e592974`, `2bb3ef8` | `GemRegistry` of a run, `GemRegistration`, and Core's gems register in their own area. Approved |
| `ff19f4f`, `6a8c6b9`, `423b912` | A file and a save name a component by the id of its asset. Approved |
| `bd84845` | The rule MG0004: a component or a script is in a file with its own name. Approved |
| `ed60900`, `50921b9` | The gems `Landscape` and `ProceduralSky`, and the component `PostProcess`. Approved |

### In work: one `LoadedGem`

The owner's note on `dc26f433`: `StartedGem` is a wrong name, and one class should flow through each step.

- `RegisteredGem` and `StartedGem` are one class, `LoadedGem`: what the gem is, what its registration gave, and
  what it runs in this run.
- `GemRegistry` is the gems of one run: `App.Start` makes it and registers Core, the CLI, the renderer and then
  each gem with `Register`. `GemServices` and Core's `Registration` object are gone.
- Core has no `Registration` class. The list of each of Core's gems is with its area: `App.RegisterCore` and
  `App.RegisterStandIns`, `BuiltInCommands.Register` for the CLI, and `Rendering.Register`.
  `App.RegisterCoreGems` registers them.
- `GemDescription` is `GemRegistration`, and `LoadedGem.Given` is `LoadedGem.Registration`.
- The code loader that had the name `GemRegistry` is `GemLoader.LoadCode`.
- `AppContext.Gems` makes the linked gems new for each run.
- `ComponentTypes` and `Assets` take Core's own types from Core's description of their run.

Checked in the cloud session, on Linux with no GPU:

- The build passes with no warning. One test file needed Core's component types: `ComponentTypesTests`.
- `Core.Tests` (1,155), `ErrorReport.Tests`, `DebugTools.Tests` and `DeferredRendering.Tests` pass.
- A headless run of the samples starts each gem and loads the world, but it does not leave "Settling": the
  software GPU of the cloud is too slow for the samples. A run of the commit before this change was not made there.
- Not checked: `query gems`, a screenshot and `restart` in a run, and a window run with a bug report. They need the
  owner's machine.

### Tests that fail on the owner's machine on `dev` too

All in `Core.Tests`: `AssetsTests.DirectoryFoldersAreTheFoldersThatTheRunReadsItsAssetsFrom`, three of
`ScreenshotCommandTests`, two of `ImportCommandTests`, three of `GemRegistryTests`, and
`CodeLoadContextTests.ADamagedAssemblyOfMagicIsLoggedWithItsPath`. They pass on Linux in the cloud session.

### The cloud session

- It needs the .NET SDK of `global.json`, `pwsh`, and the X11, Wayland and Mesa packages that the SDL build asks
  for. The first build makes the native libraries from source, which takes about 20 minutes.
- Set `DOTNET_ROOT` to the SDK folder before a run of Magic.
- `plannotator` is not there: the owner reviews a commit in the chat or on GitHub.
- Its branch is `refactor/simplify-magic-ntc8me`. The owner's `refactor/simplify-magic` is at `51bbce08` and does
  not have the commits of the cloud session.
- The cloud draws with the software driver llvmpipe. It is slow and its pictures are overexposed, so a picture
  check needs a real GPU. Use `wait loaded` in a cloud run, not `wait drawn`.
- `DOTNET_ROOT` must be set for a run, or Magic exits with 131.

## Queue, in order

1. **The run checks on the owner's machine,** for the commits from `51bbce08` to `50921b9`: a headless run with
   `query gems`, a screenshot and a `restart`, and a window run with a bug report. The cloud has no GPU.
2. **Done:** `JsonFormat.Core` is not a static.
3. **Done:** a file and a save name a component by the id of its asset. A `.meta` still names its asset type by
   the name of the class, and a script links to its class by the name of its file, so `TypeRegistry<T>` stays.
4. **Slice 18:** `src/Core/Ecs` and `src/Core/Worlds`, with `ArchEcs` and `SaveFiles` (6,000 lines).
   - Done, in review: `Placement` holds what the files of a domain or of a spawn make, out of `World`. In the files
     of the slice, only public API has XML docs.
   - Done, in review: `ArchEcs/Ecs.cs`, `IEcs`, `MaterialSets` and `ScriptValueSets` are read line by line. They
     stay as they are. `World` lost the alias `IsTimeStill`, and a restore loads its domains at the same time.
   - Done, in review: `EntityComponentCollection` is the one name for the components of an entity as values.
   - For the SOLID pass: `World` still does four things: the turn, a replace, a save, and a reopen.
   - **Agreed with the owner: the world gets the shape of Simple-Magic** (`Konfus-org/Simple-Magic`, branch `dev`,
     `src/core/ecs/domains.c3` and `src/gems/world_streaming`). The steps, each one commit for review:
     1. `Domain` is a flat list of entities, as a chunk file is now: no `Chunks`, `Globals` or `ChunkSize`. `World` has
        `LoadAsync(domain, position)`, `Unload(loaded)` and `UnloadAll()`. One domain can load many times. An entity
        with the `Global` tag stays through `UnloadAll`. A script migrates the files.
     2. A `WorldStreaming` gem with a `Chunk` component: a domain, a size and a distance. The samples get one
        `start.domain` with a `Chunk` for each old chunk file.
     3. The gem `SaveFiles` becomes `WorldPersistence` and takes the saves, for each loaded domain. `WorldChanges`
        moves into it. Core has no save logic.
     4. The replace, its six hooks, the turn and `Owner` go. Landscape, the CLI commands and the error report use the
        new calls.
     5. The docs and the tests follow.
   - Done: the steps 1, 3 and 4, in one commit, as Core does not build with one of them alone.
   - Done, in review: step 2. The entry domain of each sample has one `Chunk` for each old chunk file, with a
     distance of the width of the world, so each of them loads and the picture stays. The landscape of the Mountain
     domain stays in `Mountain.domain`. The gem has no tests: the owner asked for none.
   - Done, in review: **a realm takes the place of the `Chunk` component,** as the owner asked. A `.realm` file lists
     the domains of a world, each with optional bounds. `World.OpenAsync` opens a realm and loads its domains
     without bounds. Core loads none of the ones with bounds: the `WorldStreaming` gem loads
     them by distance and by view, as a gem with an `Update` hook. There is no interface for streaming. The samples have one realm each in `samples/Realms`.
   - Done, in review: `Prefab` and `Domain` are one asset type, `Domain`, as the owner asked.
   - The owner's three decisions: the loading screen, its fades and the settle wait leave `World`, and a project
     shows its own. A changed file makes the entities of its domain again, and the game's changes to them are lost.
     `SpawnAsync` stays for a prefab, and the project's start script spawns the player.
5. **Slice 19:** `src/Core/Media`, with the importers, `AssetWatcher` and `Terrain` (6,600 lines).
   - Done, in review: only public API has XML docs in the files of the slice. `Assets` takes the lifetime of the
     run, not the whole `App`. `Assets.cs` and `AssetLoads.cs` are read line by line.
   - Done, in review: the files of `Media/Pipeline`, `AssetCache` and the `AssetWatcher` gem are read line by line.
     They stay as they are.
   - Done, in review: the data types (`Material`, `MaterialParamDictionary`, `Texture`, `MeshParts`, `Model`, `Font`)
     and the gems `Landscape`, `DomainImporter`, `AssimpModelImporter` and `SdlTextureImporter` are read line by line.
     Two empty constructors went. The rest stays as it is.
   - Slice 19 is complete.
   - Done, in review: the default domain is `Domains/Default.domain`, and the index has no rule for a default in a
     folder of its own. The test case `Built/Notes/Default/Default.note` of
     `AssetIndexTests.ABuiltInFileNamedDefaultIsTheDefaultOfItsType` went with the rule.
6. **Slice 20:** `src/Core/CLI` (3,900 lines).
   - Done, in review: only public API has XML docs. `CommandRunner` and `SetCommand` take the lifetime of the run,
     not the whole `App`. `DomainQuery` and `DomainDigest` are instances that hold their parts, so no method passes
     eight parts on. Each file is read line by line. Slice 20 is complete.
   - For the naming pass: `query domain` prints the whole world, which holds many domains now.
7. **Slice 21:** `src/Core/Graphics` (11,500 lines).
   - Done, in review: only public API has XML docs. Each file is read line by line, and about 25 small things
     went: a handle and a record with no use, duplicate lines, inverted `if`s, stale comments, two empty
     constructors. `WorldFrame.Fill` takes the ECS, and `UpscalingSettings.GetPictureSize` takes the resolution.
     Slice 21 is complete. Next: slice 22.
   - Done, in review, from the owner's notes: a render step is a `RenderFeature` in the `RenderPipeline`, with
     `FeatureInputs`, in `Graphics/Features`. The word in comments, docs and test names is "feature". `CoreResources`
     is gone: each handle is with its one user. `BeginFeature` takes the feature. `PositionGrid` is
     `PositionPacking`. `StepRun` is `RenderTestRun`. MG0005: a member of a type that is not public is not
     `internal`. With public constructors, IDE0290 made 14 classes use a primary constructor.
   - Approved, not started: one name rule for the 34 constants structs, `<Thing>Params`, with the same name in the
     `.slang` twin; and two shared uploads, `FrameGlobals` and `ViewGlobals`. It is a slice of its own that the owner
     checks on a GPU machine. Open question: what "Surface" holds in "Surface, Frame, World".
   - Done: `PendingCount` of `GpuResourceCache`, `GpuMeshes`, `GpuTextures` and `GpuMaterials` is gone, as only
     tests read it. Its five tests now read the state of the asset, and the fake GPU counts the uploads that it
     refused. `Pack` and `PointAtFailure` of `GpuMaterials` return nothing.
   - Approved plan of the constants slice, with no `Surface` (the word means the material surface): rename to
     `<Thing>Params`, `PassHeader` and `LoadParams`; make `FrameGlobals` from `WorldConstants` with a reserved heap
     id; rename `GpuView` to `ViewGlobals` and put its row in the pass header; remove `View`, `World` and the copies
     of `Exposure` from the params; count the uploads before and after.
8. **Slice 22:** `VulkanGraphics` and `SlangShaderCompiler` (8,300 lines). Complete, with no run on a GPU yet.
   - Done: comments in place of XML docs; `cmd` is `commandBuffer`; `SlangModule.Source` is `Text`; `ShaderCompiler`
     takes the lifetime and has one `FindPath`; `VulkanSamplers` takes the API and `VulkanPipelines` the layout;
     one `Add` in `VulkanTextures`; `UnusedFrames`; `_idleTimer`, `_releaseLock`, `frameIndex`.
   - Open, for the owner (a change of behaviour, or no proof without a GPU): the stamp inside a pass in
     `VulkanTimestamps`; the `_acquired < 0` guards of `VulkanSwapchain`; one clear of the barrier lists in `Flush`;
     `AddTargetBarriers` through `AddBarriers`; the null checks of the block in `VulkanTransients`; the gauges that
     get the allocator on each call; the optimization setting read on each compile; the global session made in the
     first `Run`; the two key forms of `ShaderCache`; the log text of the placed transients.
   - Fixed after a run on the owner's GPU: `World.IsLoading` counted each streamed load, so "Loading..." stayed on
     and `wait loaded` did not end. It now counts the open of a realm and the restore of a save. Behaviour change,
     approved: `World.Streaming.SeenDistance` (1,024 m) limits the domains that load because a camera sees them.
   - For the naming pass: `ShaderCache` is a format, `Slang.Target` holds more than targets, `Asked` of
     `VulkanShaders`, `PushStages`, `levels`.
   - **Next, approved by the owner: `World` holds only the world.** Do the steps in order, one commit each, with
     the fast check, and a screenshot on a GPU for each step that changes behaviour.
     1. Take a baseline screenshot at `51bbce08` and compare the roof of the cabin: the owner sees a line there
        with fog above it. If the baseline has no line, bisect the commits since then. If it has the line, report
        where it comes from.
     2. `MaterialSets` and `ScriptValueSets` leave `World`. `MaterialSets` becomes a service, as `ScriptValueSets`
        is. `World.Flush` becomes `ScriptValueSets.FreeUnheld(IEcs)`, and the sweep of `World.Pump` moves to
        `MaterialSets`. Scripts ask for the service: a change of the public API.
     3. `App` opens the entry realm or puts the world back. `World.StartAsync` and `World.Started` go, and
        `CommandRunner` reads `IsLoading`.
     4. `World.Save`, `World.RestoreAsync`, `World.SaveHooks` and `IWorldPersistence` go (option A). For a reload
        of the gems, `App` writes the world with `JsonFormat` and reads it back, with no gem. The `WorldPersistence`
        gem keeps the save files of a game and calls `IHookIntoWorldSave` itself. First read what the gem writes
        (the open realm, the loaded domains, the script values, the globals): the snapshot of `App` must carry the
        same, or a reload loses it. Report what it holds before the change.
     5. `World.Pump` goes. `World` gets a public `ReloadAsync` for a domain and for the realm, and one place in Core
        reads `AssetChanged` and calls the `Reload` of the owner by the type of the asset.
     6. Later, a slice of its own: the other readers of `AssetChanged` (`Rendering`, `SetCommand`, the script
        `Streamer`, the `Window`) get the same `Reload` shape.
9. **Slice 23:** `DeferredRendering` (5,300 lines).
10. **Slice 24:** the ten rendering feature gems and `RenderDoc` (8,000 lines).
11. **Slice 25:** `SdlPlatform`, `ImGuiDebugUI`, `DebugTools`, `ErrorReport`, `Bridge`, the scripting gems, the
    samples' code (6,000 lines).
12. **Slice 26:** `tests/`, area by area in the same order (38,400 lines).
13. **The naming pass** (see below).
14. **The pragmatic SOLID pass** (see below).

### The naming pass

The owner's rule: the same pattern has the same names in the entire codebase.

- A registry is named `...Registry`.
- Opposite operations are a pair with the same root: `Register` and `Unregister`, `Load` and `Unload`.
- The same holds for each other pattern: one verb for a factory, one for a lookup, one suffix for one role.

Known cases from the work so far:

- The owner keeps the `Registration` class of each gem for now. The other form is `Register` on the main class of
  the gem, which the gem names in its project file.

- To decide: `GemRegistry.Register` has no `Unregister`, as each other registry. Its `Dispose` takes back each
  registration of the run. Pick one rule for all registries: a `Subscription`, or an `Unregister`.

- The registries have many names and many add methods: `TypeRegistry<T>`, `ComponentTypes`, `ScriptTypes`,
  `DebugViews`, `Commands`, `RenderSteps`, `Services`, `GemRegistry`, `TagNames`, `MaterialSets`,
  `ScriptValueSets`, `HandleRecords`. Their add methods are `Register`, `RegisterTypes`, `RegisterWith`, `Add` and
  `Provide`. Most return a `Subscription` and have no `Unregister`.
- `LoadedGems` is loaded by `GemLoader.Load`, and its `Dispose` unloads the code.
- `StartedGems` starts, and its `Dispose` ends.

The section "Survey" at the end of this file has the counts. First give the owner one table of each pattern with
the one name that it gets, for a yes, before any rename.

### The pragmatic SOLID pass

The owner's rules for this pass. Do not use them to make many small files, pass-through wrappers or interfaces
with one use.

- **Single responsibility:** split coordination, pure logic and I/O. No class that is a dumping ground. A method
  whose description needs "and" is split.
- **Open/closed:** no property with a public setter that other classes use to bolt on behaviour. Tell, do not ask.
  Extend with composition or data, not with more `if` flags.
- **Liskov:** composition before inheritance. No base class only for shared helpers. No partial implementation.
- **Interface segregation:** small interfaces. No interface with one implementation, unless it is a real edge
  that a test must fake.
- **Dependency inversion:** abstract only the volatile edges. No hidden dependency: no static singleton, no
  `DateTime.Now`, no `Guid.NewGuid()`, no `Environment`, no service locator inside logic.
- **State:** `private set`, `init` or `readonly` by default. One `enum` in place of three or more `bool` flags. No
  field for what can be computed. Few private fields.
- **Data flow:** pass the values that a method needs, not the whole object. Pure `static` functions for
  calculations. Return new state in place of a `void` mutation. No `bool` flag parameter.
- **Flat:** no middleman that only forwards. Guard clauses first, at most two levels of nesting. A linear pipeline
  in place of mutations across classes.

Points where these rules meet a standing decision, for the owner to decide before the pass:

- The seams (`IEcs`, `IWindow`, `IGraphicsApi`, `IFileSystem`, `IDebugUI`) are large interfaces by design. The
  rule of 1 to 3 methods does not fit them.
- `Services.Get<T>()` in a registration is the composition root, not a service locator in logic. `GemServices.Take`
  asks for `Assets` when a part needs them, because `Assets` is a part itself.
- `LoadedGem` has properties with setters that `GemServices`, `StartedGems` and `FrameHooks` write.
- `World.SaveHooks` and `World.LoadingHooks` are set from `App.Start`.

## Findings that still need the owner's yes

From the reviews of part 2: GRAPHICS-1 (delete `query resources`), GRAPHICS-2, GRAPHICS-7; GRAPH-1, 8, 9, 11, 12,
13; WORLDS-1, 3, 5, 6, 7, 8, 9, 11, 13; CLI-8 to CLI-16; MEDIA-1, MEDIA-9. The reviews are in `Build/Reviews/` on
the owner's machine, which does not travel: ask the owner for them, or check each area again.

## Open notes

- The window hold during a capture is not proven by a picture. The owner was asked to look one time at the window
  while `report` runs in the samples.
- `FrameBudget.ps1` reads Info lines that the terminal no longer shows.
- `new asset` with a relative path fails.
- The docs can still say that a bug report switches the shown debug view.

## Behaviour changes to name at "finish"

- The export of assets is removed. The references, the visual tests, the Blender plugin and LFS are gone.
- `Capture.ps1 -Commands`, and viewpoints (`Viewpoint.*`).
- The world constants row uploads each frame.
- The error for a duplicate debug view names the gem.
- A CLI `flush` lands in the next world step.
- `ScreenshotRequested` has an optional `View`. A bug report no longer changes `Debug.Views.Shown`, and each debug
  view gets one frame. The window holds its picture during a capture. A canceled capture leaves its asks in the
  queue of the renderer.
- `Subscription.None` is new public API.
- `Project.Read` is no longer public API.
- `GemDescription` has the name `GemRegistration`: each gem and each project with a `Registration.cs` changes one
  word.
- A `.prefab`, `.chunk` or `.global` file names a component by the id of its asset, as
  `"components": [ { "id": 7018, "values": {} } ]`. A file of the old form does not read.
- The component structs of Core are in the namespace `Magic.Resources.Components`, and `Terrain` is in
  `Magic.Landscape.Resources.Components`. `ComponentTypes.Find` takes an id, not a name. `Component` is a new asset
  type.
- The gem `Terrain` has the name `Landscape`, so its component keeps the name `Terrain`: each project that lists the
  gem changes one word.
- The gem `Sky` has the name `ProceduralSky`, so the `Sky` component needs no alias. Its asset paths start with
  `ProceduralSky/`, and each project that lists the gem changes one word. The setting keys `Rendering.Sky.*` stay.
- The component `PostProcessing` has the name `PostProcess`, and `WorldFrame.PostProcessings` is `PostProcesses`. A
  CLI path such as `room.postprocessing` is now `room.postprocess`.
- The save format has version 2.
- `EntityChange.Set`, `WorldChanges.Added` and `WorldChanges.Made` hold `EntityComponentCollection`, not a dictionary by type. A save of version 1 does not load.
- `EntityChange` and `WorldChanges` hold the components of an entity by `Type`, not by the name of the struct.
- The analyzer rule MG0004 is new: a component or a script is in a file with its own name.
- The world has the shape of Simple-Magic:
  - A `.domain` file is a flat list of entities, as a `.prefab` file is. The `.chunk` and `.global` files, the
    `chunkSize` setting and the `DomainImporter` gem are gone: the `PrefabImporter` gem reads `.domain` files.
  - `World` has `LoadAsync(domain, position)`, `Unload`, `UnloadAll` and `Domains` of `LoadedDomain`. `OpenAsync`
    unloads all and loads one domain. An entity with the tag `global`, and each entity that the game made, stays
    through an unload.
  - The loading screen, the cover and its fade (`Rendering.Output.CoverFadeSec`), the settle wait, the preload of a
    domain before it shows, `Project.LoadingScreen` and the `Loading` domain of Core are gone. The debug lines show
    `Loading...` and no step.
  - `Project.Player` and the automatic spawn of the player are gone. The entry domain of each sample places the
    player prefab at its spawn.
  - `Realm`, `RealmDomain`, `Bounds`, `LoadedRealm` and `World.Realm` are new public API, and
    `.realm` is a new file type. `World.OpenAsync`, `Project.EntryPoint` and the commands `open` and `go-to` take a
    realm, not a domain. The save format has version 4: a save holds the open realm.
  - `Prefab` is gone: a prefab is a `Domain`. `PrefabPart` has the name `DomainPart`, a `.prefab` file is a
    `.domain` file, and a part names a placed domain with `"domain": { "id": N }`. `World.SpawnAsync` takes a domain
    and stays, because a spawn makes a copy each time and a load at one place makes one. The gem `PrefabImporter`
    has the name `DomainImporter`. The sample prefabs `Cabin` and `Player` are `samples/Domains/House.domain` and
    `samples/Domains/Player.domain`.
  - The `Chunk` component of the `WorldStreaming` gem is gone. The gem streams by the distance to a camera
    (`World.Streaming.Distance`, 256 m) and by the view of a camera, and unloads after `World.Streaming.UnloadSec`
    (10 s). The sample cameras have no far limit, so each domain in front of the camera loads.
  - A changed `.domain` file makes its entities again: the changes of the game to them are lost. An entity that
    was spawned from a prefab no longer follows the file of the prefab.
  - `IHookIntoDomainLoading`, `Owner`, `SpawnedPart`, `ISaveSerializer`, `SaveData`, `WorldChanges`, `EntityChange`
    and `WorldFrame.Domains` are gone from Core. `IWorldPersistence` is new public API.
  - The gem `SaveFiles` has the name `WorldPersistence`. The save format has version 3: a save holds each loaded
    domain with its position and its changes. `World.Save` runs on the game thread in one step.
  - `Terrain` has `Size` in metres in place of `Chunks`, and the section comes from the position of the entity. A
    terrain at a place that is no corner of a section logs no error.
  - A load that the end of the run cancels is no error of the sky or of a lookup table.
  - The gem `WorldStreaming` and its `Chunk` component (id 7201) are new. The chunk domains of a sample load one in
    each frame after the entry domain, the nearest first, and no longer all before the first picture.
  - `World.LoadAsync` gives the loaded domain when the domain is there at the position, or loads there.
  - A script starts while a domain loads. Before, no script started during a load.

Tests changed in their setup only: `GpuMeshesTests`, `GpuMaterialsTests`, `GpuFailuresTests`, `DebugViewsTests`,
`ReportRun`, `GemsTests`, `GemRegistryTests`, `TypeRegistryTests` (the name), `TestRun`, `FakeContext`,
`ComponentJsonConverterTests`, `AssetsTests`, `ComponentTypesTests`, `ImporterTests` of `PrefabImporter`,
`SaveSerializerTests`, `SaveCommandsTests`, `SectionLoaderTests`. No test checks less.

Tests that went with a behaviour that the owner removed, for the world in the shape of Simple-Magic:

- `CoverTests`, `ImporterTests` of `DomainImporter`, and the test of `CoverFadeSec` in `OutputSettingsTests`.
- In `WorldTests`: the tests of the six load hooks, the loading screen, the settle limits, the player spawn, the
  chunks, and a prefab file that the open world and the spawned entities follow. The tests of a save and a restore
  are now `PersistenceTests` of the gem.
- In `StreamerTests`: the six tests of a spawned entity that follows its prefab file, and the test that a changed
  file keeps a value that the script changed.
- In `SectionLoaderTests`: the tests of the load hooks, of a terrain in no chunk, and of a terrain that is at no
  corner of a section.
- In `SaveSerializerTests`: the test of an added entity, as a save has no such list now.
- In `StreamerTests`: the test that no script starts while the world loads.

## Survey

A script scan of the 591 `.cs` files of `src` and `samples`, not a compiler analysis. It ran while `LoadedGem` was
in work, so lines in `src/Core/Gem` can be off. Check each case again before a change.

### Naming

**Registries.** No method named `Unregister` exists: a registration is taken back by the `Dispose` of a
`Subscription`.

| Add verb | Returns | Where |
| --- | --- | --- |
| `Register` | `Subscription` | `TypeRegistry<T>`, `ComponentTypes`, `ScriptTypes`, `Commands`, `DebugViews`, `RenderSteps`, `Settings`, `Log` |
| `RegisterTypes`, `RegisterGenerator`, `RegisterImporter` | `Subscription` | `Assets` |
| `RegisterWith(Assets)` | `Subscription` | `IAssetImporter`, `IAssetGenerator` (the other direction) |
| `Add` | `Subscription` | `Services` |
| `Add`, `AddFromFile` | the added thing | `TagNames`, `MaterialSets`, `ScriptValueSets` |
| `AddDirectory` | nothing, no remove | `Assets` |
| `GetOrLoad` | a handle, never freed | `NativeLibraries` |

- Only `TypeRegistry` and `GemRegistry` have the suffix, and `GemRegistry` is a static loader, not a registry.
- A duplicate name has three answers: an error at the lookup (`TypeRegistry`), a logged refusal (`Commands`,
  `DebugViews`, `Settings`, `Assets`), or a throw (`RenderSteps`).

**Opposite pairs.** Counts of declarations: `Create` 140, `Add` 68, `Register` 50, `Load` 31, `Destroy` 24,
`Start` 21, `Free` 21, `Take` 19, `Begin` 15, `End` 15, `Remove` 13, `Open` 11, `Publish` 7, `Close` 6, `Stop` 3,
`Unload` 2. None: `Unregister`, `Subscribe`, `Enable`.

- The life of a gem: `Load`, `Start`, "ends" in comments, `Dispose`, `EndWithRun`. The error texts say "was not
  started" (7), "was not loaded" (4) and "was not registered" (1).
- `Start` with `Stop` (`IScript`, `Threads`, `MetricsSampler`) but `Start` with `End` (`App.StartCritical`,
  `OwnerOutput.StartLog`, the `Streamer` of `CSharpScripting`).
- GPU objects: `Create` and `Destroy` in `IGraphicsApi`, `Create` and `Free` in the Vulkan layer.
- "Drop what is unused" has seven names: `UnloadUnused`, `DestroyUnused`, `FreeUnheld`, `Sweep`,
  `DropUnusedSpawnedFrom`, `ForgetOld`, `ForgetOtherCameras`.
- `RenderGraph`: `Begin` a pass, `EndOpenPass` and `EndPass`, `Finish` the graph, `EndView`.
- Between threads: `Publish` and `Take`, `Publish` and `TakeNewest`, `Publish` and `Return`.
- One half only: `RenderState.BeginFrame`, `IGraphicsApi.BeginUpload`, `VulkanSwapchain.Acquire`,
  `World.EnterTurnAsync`, `Threads.Enter`. `IEcs` adds with `Set` and removes with `Remove`.

**Factory verbs.** `Create` is the rule (140). `Make`, `New` and `Build` are not used for a factory. The cases
that differ: `GpuFrustum.FromClipFromWorld`, `GpuVertex.Pack`, `PositionGrid.Fit`, `TagNames.Add` beside `Tag.Create`, and `RenderGraph.GetTexture`,
`GetKept`, `GetConstants` and `GetRows`, which make or fetch.

**Lookup verbs.** `Services` has a rule: `Find` returns null, `Get` throws. The rest does not keep it.

- `Find` (70): 31 return null, 13 a `Result`, 21 a plain value, 5 nothing. `DebugViews.Find` returns null, and
  `ComponentTypes.Find` a `Result`.
- `Get` that returns null: `Assets.GetPath`, `GpuResourceCache.GetError`, `GpuLookupTable.Get`,
  `VulkanShaders.Get`, `SectionLoader.GetTerrain`. `StepInputs.Get` returns a default and marks the input missing.
- `TryGet` (22): 9 are `bool` with `out`, 13 return a `Result`, most in `GpuResources`.

**Suffixes.**

- One role, many suffixes. A registry: `Registry`, `Types`, `Views`, `Steps`, `Commands`, `Services`, `Settings`,
  `Names`, `Sets`, `Libraries`, or none (`Log`, `Assets`).
- One suffix, two roles: `JsonTypes` and `ComponentTypes`; `RenderViews` (data) and `DebugViews`; 22 `*Settings`
  data classes and `Settings`; `GpuCommands` and `Commands`.
- The CLI: 14 `*Command`, 9 `*Query` that are commands too, `SaveCommands`, `BuiltInCommands`.
- Between threads: `FrameHandoff`, `WindowHandoff`, `Mailbox`, `EventCoordinator`, `RendererChanges`.

### SOLID candidates

- **Interfaces with one implementation:** 18 of 38. Twelve have a test fake. Six do not: `IExtraGeometry`,
  `IWorldSettings`, `IEventQueue`, `IAssetHandle`, and the non-generic `IAssetImporter` and `IAssetGenerator`.
- **Interfaces with more than 5 members:** `IEcs` 19, `IFileSystem` 19, `IDebugUI` 18, `IGraphicsApi` 15,
  `IInput` 6, `IWindow` 6, `IHookIntoDomainLoading` 6.
- **Setters that another class writes,** about 20 in Core: `LoadedGem` (4), `RenderStep.RetrySec`, `Failure`,
  `Ticks` and `Last`, `World.IsPaused`, `SaveHooks` and `LoadingHooks`, `RenderGraph.Gpu` and `IsWindowHeld`,
  `App.Window` and `Owner`, `Log.MinLevel` and `IsErrorFatal`, `IInput.IsKeyboardTaken` and `IsBlocked`,
  `IClipboard.Text`, `Critical.StartedTimestamp`.
- **Flag parameters:** 73 `bool` parameters, not all flags. Clear ones: `World.HideAsync(isAtOnce)`,
  `World.ReplaceAsync(isClearingGlobals)`, `Log.Info(onScreen)`, `IFileSystem.EnumerateFiles(recursive)` and
  `Delete(recursive)`, `JsonFormat.Write(includesDefaults)`, `GpuResources.KeepWrite(isLeftOut, isUpload)`,
  `RenderGraph.Use(isWrite)`, `GemRegistry.Load(isProject)`, `CasterDepth.Draw` (2), `VulkanDevice.CreateInstance`
  (4).
- **Three or more `bool` as state:** `GpuResources` (4), `VulkanShaders.Asked` (4), `ProbeCube`, the `Input` of
  `SdlPlatform`, `DebugUI`.
- **Pass-through:** 28 members that only forward. `ScriptTypes` only forwards to `TypeRegistry`, and
  `ComponentTypes` adds one method. Others: `RenderFrame.Fail*` (4), `GpuResources.GetDescription`,
  `ReadBackAsync` and `IsLeftOut`, `Assets.GetDependencies` and `FindFile`.
- **Static and hidden:** no mutable static field. `HandleRecords` uses `AsyncLocal`. `DateTime.UtcNow` and `Guid.NewGuid` are each used one time, in `FileSystem`.
  `Environment` is read in `Assert`, `FileLogger`, `ProcessMemory`, `Slang`, `VulkanDevice` and two registrations.
- **"And" in a name:** `ReportWindow.CaptureAndWriteAsync`, `VulkanTransients.WaitAndUnplace`.
- **`Services.Get` outside a registration:** 31. `App` 17, `OpenCommand` 4, `OptionsCommand` 2, the gem start 7,
  `Program` 1.
- **Size:** `Assets` 1,432 lines, `World` 1,337, `RenderGraph` 1,160, `GpuResources` 898, `VulkanDevice` 872,
  `Rendering` 835, `GpuMaterials` 817. 46 methods have more than 80 lines. The longest: `RenderDrawLists` 364 (the
  culling of `DeferredRendering`), `RenderOcclusion` 231 (`SkyOcclusion`), `RenderEffects` 230 (`PostProcessing`),
  `VulkanRecorder.Run` 219, the constructor of `VulkanDevice` 172.
