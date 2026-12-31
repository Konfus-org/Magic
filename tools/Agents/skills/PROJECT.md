# Project rules

All that is Magic's own: its scripts, commands, paths, limits, values and the rules that its hooks hold. A skill
names none of these. It points here. The rules that are not Magic's own are in the skills
([AGENTS.md](../../../AGENTS.md) says where).

## QA size

The plan names the QA size of the branch, and the user's yes to the plan confirms it. The finish skill reads it.

| Size | What counts | Agent QA | Human QA |
| --- | --- | --- | --- |
| Small | Docs and tool files alone, or one code file with 20 changed lines or fewer, with no public API change and no new dependency | No | No |
| Medium | More than Small, with no behavior that a person must try | Yes | No |
| Big | A new feature, a behavior change that a person can run, play or see, or a change at the `Visual` level | Yes | Yes |

The merge guard refuses a `git merge` in the main checkout until the branch has a stamp and a QA `PASS`. A branch
whose diff is Small by this table needs no `PASS`. The guard counts only files and lines: the plan, not the guard,
rules out a public API change or a new dependency.

## Dependencies

- Dependencies come from NuGet. Never vendor or copy an external library. A port of a technique, with its license,
  is allowed (the rendering skill).
- A new gem is a decision that needs the user's yes (the slice skill, "Decisions").
- Generated code comes from a generator, a headers list or a csproj item. Change that, not the code.
- Tests follow [Tests](../../../docs/TESTS.md).

## Documentation Rules

The rules for each doc and comment are in the [ste-docs skill](ste-docs/SKILL.md). These are Magic's own:

- Outside configuration files, name another gem by its role ("the GPU provider"), never by its name.
- A name that the engine reserves, such as the `Resources` folder, is permitted in a doc.
- A gem has no README. It has a section in [Gems](../../../docs/GEMS.md), which says what a user of the gem must
  know.
- The area docs are in `docs/` ([AGENTS.md](../../../AGENTS.md), "Before You Edit").
- Each gem with ported code has a `THIRD-PARTY-NOTICES.md` that names each source, its commit and its license.

## Branches and Merges

The rules of a branch, a pull and the one merge are in the [finish skill](finish/SKILL.md#branches-and-merges).
These are the rules of `dev` and `main`. They are for agents, and the git hooks hold them
([Git hooks](../../../docs/TOOLS.md#git-hooks)).

- `dev` takes no direct commit. A change gets into `dev` only as the final merge of a branch.
- `main` takes only the merge of `dev`, through a pull request on GitHub. No other branch merges into `main`, and
  no commit is made on it.
- The user pushes. An agent does not push `dev` or another branch, and never `main`.
- The main checkout stays on `dev`, the merge target.
- A commit whose subject starts with `FORCE: `, as `FORCE: fix: ...`, passes these checks. An agent writes
  `FORCE:` only when the user tells it to in the chat, for that one commit.

## Worktrees

- **Name:** `<type>/<feature>` in kebab-case, for example `fix/material-cache-leak`. Types: `feature` or `feat`,
  `fix`, `refactor`, `docs`, `test`, `build`, `ci`. The feature is two to four words that say what the branch does,
  as a person names it, with no random suffix, no number and not the words of the user's message. If the app named
  the branch, rename it when the brief is agreed, before the first commit: `git branch -m <type>/<feature>`.
- **Merged branches:** each merge into `dev` deletes the branches that no worktree holds and whose work is in `dev`.
  It lists each other branch that no worktree holds (the finish skill, Merge). Never delete a branch that has work
  outside `dev`: ask the user.

## Commits

The subject is `type: subject`, with no scope or area prefix, as `fix: free the material cache`. The git hook writes
the type from the branch's name ([Git hooks](../../../docs/TOOLS.md#git-hooks)). A commit has no co-author line. Nothing
in code, comments, commit messages or branch names hints that the work was generated.

## Validation

Validation means running what the change can affect. `tools/Scripts/AgentTaskComplete.ps1` picks the level from the
diff against the merge target, formats, runs the steps of that level, and stamps the validated state.

| Level | For | Runs |
| --- | --- | --- |
| `Docs` | Markdown, comments, docstrings, and the tool files in `tools/Scripts/`, `.claude/`, `.githooks/` and `.github/`, and `.worktreeinclude` | Nothing. It only stamps the state |
| `Code` | Each other change of code or assets | The build, the tests, and the samples headless |
| `Visual` | A `.slang` file, or a file in a rendering gem, the graphics gem, the shader compiler gem, `src/Core/Graphics/` or `src/Core/Resources/Shaders/` | The build, the tests, and a screenshot of each domain of the samples to look at |

- **The fast check** of a slice: `tools/Scripts/Validate.ps1 -Only Build`. For a changed shader, also read the log of
  one headless run that compiles it ([Verification runs](#verification-runs)).
- **When:** run the script one time, in the finish skill, on the branch that merges into the main checkout's branch.
  Run it again only after a later edit or pull. A state that has a stamp at its level returns at once.
- **The level:** `-Change <level>` asks for a level by hand, only when the user asks for it.
- **A change to a picture** needs the user's yes to its pictures, before and after, ahead of the finish skill (the
  rendering skill, The user's check of the picture).
- **Engine change:** a change to code, shaders or assets that Magic builds or loads. Only an engine change gets a
  run of Magic. A change of Markdown, comments or docstrings alone runs no build, no test and no run of Magic. The
  check of a tool file is that tool on a small input.
- **Warnings:** each warning fails the build, except those of unused code and unreachable code, which stay warnings
  (`Directory.Build.props`). Fix a warning at its cause, and do not suppress it. Name each warning that stays in
  your summary.
- **Configuration:** build and run `Debug`. Measure and profile only in `Optimize`. The one exception is the frame
  time of a `Debug` build against the frame budget (the rendering skill). Use `Release` only when the user asks.

## Commands

The scripts run under `pwsh` and Windows PowerShell ([Tools](../../../docs/TOOLS.md)).

| Use | Command |
| --- | --- |
| Validate and stamp | `tools/Scripts/AgentTaskComplete.ps1` |
| Validate one step | `tools/Scripts/Validate.ps1 -Only Build`, `Test`, `Headless` or `Screenshot`, with `-Project` for one sample ([Tools](../../../docs/TOOLS.md#script-notes)) |
| Run the app | `tools/Scripts/Run.ps1 -Project <project> -Headless -Commands 'wait loaded', <commands>, 'exit'`. It exits `2` at the first error |
| Take a screenshot | `tools/Scripts/Screenshot.ps1 -Project <project> -Commands <commands>`. It runs a project until its world loads and prints the screenshot's path. Use `-Domains` to reach what the samples do not show |
| Run one test project | `dotnet test --project tests/Gems/<Gem>/<Gem>.Tests.csproj` |
| Read a value while the app runs | The CLI command `query <setting>` |
| Measure against the frame budget | `tools/Scripts/FrameBudget.ps1 -Configuration <configuration>`, in a profiling turn ([Tools](../../../docs/TOOLS.md#framebudgetps1)) |
| Take or release a profiling turn | `tools/Scripts/Profiling.ps1` (the [profiling skill](profiling/SKILL.md)) |
| Take the pictures of a change, before and after | [Pictures for the user](#pictures-for-the-user) |
| Make a gem | `dotnet new magic-gem --name <Name> -o src/Gems/<Name>`, from the repository root ([New gem](#new-gem)) |
| The user's review, QA and the final merge | The [finish skill](finish/SKILL.md) |

- **Run Magic:** start Magic only with `tools/Scripts/Run.ps1`, or with `Screenshot.ps1` and `Validate.ps1`, which
  run it themselves. `Magic --help` opens nothing, so it is allowed.
- **Run slots:** the scripts that run Magic or the tests wait for a free run slot first, so only `MAGIC_RUN_SLOTS`
  runs (1 if not set) go at the same time, from all sessions. A `dotnet test` of one test project takes no slot: do
  not run all the tests in another way.
- **Profiling turns:** while another branch's profiling turn runs, the scripts that run Magic or the tests wait for
  it to end. On Windows, their builds and formats run at once, at idle priority. A `dotnet build` or test run is
  refused in that time: build with `tools/Scripts/Validate.ps1 -Only Build`.
- **Logs:** `Logs/` beside the Magic executable. Each process writes `Logs/<start time>_<process id>.log`, and
  `query log` prints its path. A crash writes `Crashes/<time>.crash`
  beside the executable, with the id of the process. When a script started the run, a crash in native code writes
  it too, with the stack from stderr, and a minidump `Crashes/Magic_<process id>.dmp`.

## Agent hooks

The agent hooks in `.claude/settings.json` refuse what breaks a rule, and each refusal says what to do.

- The merge guard is in [QA size](#qa-size).

## Time limits

The usual limit of each command (the [timeouts skill](timeouts/SKILL.md)). A wait for a run slot or a profiling
turn ([Commands](#commands)) adds its time to the limit.

| Command | Limit |
| --- | --- |
| One test project | 5 minutes |
| All tests | 15 minutes |
| A build: `tools/Scripts/Validate.ps1 -Only Build` | 10 minutes |
| `tools/Scripts/Run.ps1` | Its `-Seconds` and one minute more, or 11 minutes |
| `tools/Scripts/Screenshot.ps1` | Two times its `-Seconds`, or 20 minutes |
| `tools/Scripts/AgentTaskComplete.ps1` or a full `tools/Scripts/Validate.ps1` | 60 minutes |
| `tools/Scripts/Profiling.ps1 -Minutes <n>`, the wait for the turn | 11 minutes |
| `tools/Scripts/FrameBudget.ps1` | 6 minutes |
| The user's review | 4 hours |

## New gem

What the [new-gem skill](new-gem/SKILL.md) needs:

- **What a gem is:** [Gems](../../../docs/GEMS.md#what-a-gem-gives), and the rules for its code in the
  [Code Standards](../../../docs/CODE_STANDARDS.md#gems).
- **The template:** `dotnet new magic-gem --name <Name> -o src/Gems/<Name>`, from the repository root
  ([Templates](../../../docs/TOOLS.md#templates)). Only its csproj gives its `Description`, `Version` and `Authors`.
  For a gem that calls a C library, add `--native` and its options
  ([A gem that calls a C library](../../../docs/TOOLS.md#a-gem-that-calls-a-c-library)). A C# binding to a C library
  follows the [native libraries](../../../docs/GEMS.md#native-libraries) rules.
- **Its doc:** a section in [Gems](../../../docs/GEMS.md) ([Documentation Rules](#documentation-rules)).
- **Its run:** add it to the gems of `samples/Samples.magic`, and add a domain under `samples/Domains/` that shows
  it. Then validation runs it.

## Swarms

What the [parallelize skill](parallelize/SKILL.md) needs:

- **Files that each slice can touch:** `src/Magic.slnx`, `Directory.Packages.props`, `Directory.Build.props`,
  `Directory.Build.targets`, `AGENTS.md` and `docs/`.
- **The check of a merge into the root:** `tools/Scripts/Validate.ps1 -Only Build`, if the slice is an engine change
  ([Validation](#validation)).
- **A fix that the user's eye checks:** open Magic in a window for the user with `tools/Scripts/Run.ps1`, at the
  view that shows the fixes.
- **Reviews of an area** (the cleanup skill) go to `Build/Reviews/`. Git does not track that folder. An area is a
  gem, or a folder of Core.

## Profiling

What the [profiling skill](profiling/SKILL.md) needs:

- **The turn:** take it with `tools/Scripts/Profiling.ps1 -Minutes <n>`, at most 20. Release it with
  `tools/Scripts/Profiling.ps1 -Release`.
- **The configuration:** `Optimize` ([Validation](#validation)).
- **The process id:** `(Get-Process Magic | Where-Object Path -like '<worktree>*').Id`.
- **GPU and VRAM:** do not use `-Headless`. A headless run can use a software device.
- **Traces and dumps:** `Build/profiles/`.
- **The frame budget:** `tools/Scripts/FrameBudget.ps1` ([Tools](../../../docs/TOOLS.md#framebudgetps1)).

The check run. The first two commands remove the caps on the frame rate. Keep `Rendering.VSync` off.

```powershell
tools/Scripts/Run.ps1 -Configuration Optimize -Project <project> -Seconds 150 -Commands `
  'set Window.UnfocusedMaxFrameRate 0', 'set Window.MaxFrameRate 0', 'wait loaded', 'wait 10s', 'query metrics all --every 20', 'wait 61s', 'exit'
```

Magic measures itself on its `Magic.*` meters and the `System.Runtime` meter of .NET
([Debugging](../../../docs/DEBUGGING.md#measuring)). The CLI command `query metrics <category> --every <seconds>`
logs them. Read `magic.core.*`, `magic.gems.<gem>.*` and `dotnet.*`.

| Area | Instruments | Commands |
| --- | --- | --- |
| Frame | `frame.duration`, `frame.work.duration`, `render.frame.duration` | |
| CPU | `step.duration`, `gem.hook.duration` | |
| GPU | `gpu.frame.duration`, `gpu.pass.duration` | `query metrics gpu` lists the passes |
| VRAM | `gpu.memory.usage`, `gpu.memory.host`, `gpu.memory.driver_usage`, `gpu.memory.driver_budget`, `gpu.memory.blocks`, `gpu.memory.limit` | `query vram` lists the resources that hold the most |
| RAM | `process.memory.usage`, `gc.last_collection.memory.committed_size`, `gc.last_collection.heap.size` | |
| Allocations | `gc.heap.total_allocated`, `gc.collections`, `gc.pause.time` | |

For VRAM, compare `usage` with `limit`, and `driver_usage` with `driver_budget` where the driver gives them. `host`
is the host memory of the blocks. The driver limits `blocks` to a few thousand.

## Rendering

What the [rendering skill](rendering/SKILL.md) needs. The skill holds the rules.

### Aim and frame budget

- **The aim** is the lighting quality of UE5 Lumen and Nanite. The user judges each picture.
- **The budget:** in the Cabin domain of the samples at 1920×1080, a Debug build runs at 200 fps or more (5.0 ms
  each frame), and an Optimize build at 400 fps or more (2.5 ms each frame). `tools/Scripts/FrameBudget.ps1` judges
  it. The GPU time row has no limit.
- **The light in the test scene** runs from 0.1 to 100,000 nits.

### Engine invariants

Each row is true of Magic's renderer. To change one is the user's decision.

| Invariant | Magic | Where |
| --- | --- | --- |
| Host | C#. Vulkan through Vortice.Vulkan. Slang through its C library, in process | `VulkanGraphics.csproj`, `Slang.cs` |
| Axes | Left-handed: +Y up, +X right, +Z forward. 1 unit is 1 m. Front faces are clockwise | `Transform.cs`, `VulkanPipelines.cs` |
| Matrices | Row vectors (System.Numerics). Slang compiles row-major | `ViewMatrices.cs`, `SlangWorker.cs` |
| Depth | Reverse-Z with no far plane: 1 at the near plane, 0 at infinity. `D32Sfloat`, `GreaterOrEqual`, a clear to 0 | `Rendering.cs`, `DepthMode.cs` |
| API | Vulkan 1.3 or later, with `synchronization2` and dynamic rendering. No `VkRenderPass` | `VulkanDevice.cs` |
| Barriers | A pass declares what it reads and writes. The GPU provider puts in the barriers. Never write a barrier by hand | [Change the renderer](../../../docs/RENDERING.md#change-the-renderer) |
| Bindings | One bindless heap in set 0, and a push constant of 16 bytes. A shader reads each resource through a heap reference | `Core/Heap.slang`, `Core/Pass.slang` |
| Shared structs | Scalar buffer layout, the same bytes as a C# struct with `Pack = 4` | [Shader Standards](../../../docs/SHADER_STANDARDS.md) |
| Shaders | Profile `spirv_1_6`, entry point names kept, warnings as errors | `SlangWorker.cs` |
| Resources | A pass asks for each texture and buffer by name and description in each frame. The same description gives the same resource. A transient texture keeps no contents between frames | [Change the renderer](../../../docs/RENDERING.md#change-the-renderer) |

### Views

The test scene is the Cabin domain of `samples/Samples.magic`. A held view is an entity with only a `Transform` and
the tag `render-reference`, in the globals of its domain. The CLI command `go-to <entity>` puts the camera there, so
two runs show the same picture. `query domain --tags render-reference` lists the held views of a domain. To add one,
add such an entity: a positive pitch turns the camera down.

| Entities, each with `ReferenceView.` before its name | Where |
| --- | --- |
| `CabinWall`, `CabinRoom`, `CabinDoor`, `CabinCeiling`, `CabinFireplace`, `CabinLantern`, `CabinWalk` | Inside the cabin |
| `CabinSurfaces`, `CabinSurfacesClose` | Inside, at the table of the test surfaces, from a mirror to a rough one |
| `CabinWindowGlow`, `CabinOutside` | Outside, at the cabin |
| `CabinTrees`, `Mountains`, `TreeUnder` | The forest and the far geometry |
| `LeakRoom` | A sealed room in the open sun, in the LightLeaks domain. No light of the sun or the sky can be in it |
| `CaveMouth`, `CaveDeep` | A tunnel that turns, so that the sky does not reach its end, in the LightLeaks domain |
| `VolumesRectLights` | The light lab of the rect lights, in the Volumes domain |

The hours that show the most are 8, 12, 16 and 22.

### The look

The scene leans to stylized realism. The sky fill, the fire and the lantern are stronger than the real thing.

| Value | Where |
| --- | --- |
| The sky's light | `Brightness` of the `Sky` component in the `globals.global` of the domain. `query Rendering.Sky.Brightness` prints it |
| The fire and the lantern | The cabin's prefab |

The fire and the lantern each hold a `Flicker` script, which moves their intensity each frame. Before a still
picture, take the script off and set each intensity ([Pictures for the user](#pictures-for-the-user)).

### Pictures for the user

The steps are in "The user's check of the picture" of the rendering skill. One run takes one picture of a held view
at an hour, and prints its path:

```powershell
tools/Scripts/Screenshot.ps1 -Size 1600, 900 -Commands `
  'set player.scriptcontainer ''[{"id":100412}]''', `
  'set fire.scriptcontainer ''[]''', 'set fire.pointlight.intensity 760', `
  'set lantern.scriptcontainer ''[]''', 'set lantern.pointlight.intensity 320', `
  'set Day.Hour <hour>', 'go-to ReferenceView.<Name>', 'wait 120'
```

- The first line leaves the player only its controller, so the camera does not turn.
- The fire and the lantern lines hold the two lights still. Only the Cabin domain has them: leave them out in
  another domain.
- For a view of another domain, send `open <domain>` and `wait loaded` first.
- The last line waits for the light and the exposure to settle at the view.
- **Before:** run it in a worktree that holds the merge target, built there, or in your worktree before the first
  edit. **After:** run the same line on the change.
- Copy each picture to a name with its view, its hour and `before` or `after`. A later run can write over a
  screenshot.
- **In motion:** `set player.scriptcontainer '[{"id":100411,"degreesPerSec":<speed>},{"id":100412,"spin":{"id":100411}}]'`
  turns the camera. Take a `screenshot` after each `wait <frames>` of the turn, with the same lines before and after.
- Show the user each pair in the chat, the before beside the after, at full size.

### Rendering commands

The options of each script are in its help and in [Tools](../../../docs/TOOLS.md).

| Role | Command |
| --- | --- |
| A picture of a view, before and after a change | [Pictures for the user](#pictures-for-the-user) |
| The frame budget | `tools/Scripts/FrameBudget.ps1 -Configuration <configuration>` |
| Magic's light before the exposure, as a PFM | The CLI command `screenshot --hdr`, in place of `screenshot` |
| The light at an hour | The CLI commands `set Day.Hour <hour>`, then `query Rendering.Sky.Sun` |
| A RenderDoc capture of a view | `tools/Scripts/Capture.ps1 -Commands 'go-to <entity>', 'set Day.Hour <hour>', 'wait 120'`, then `tools/Scripts/ReadCapture.ps1 -Capture <file.rdc>` ([RenderDoc capture](../../../docs/DEBUGGING.md#renderdoc-capture)) |

### The engine's own commands

A tool asks the engine with `query domain`, `query components`, `query asset`, `query Rendering.Sky.Sun`,
`query Rendering.Sky.Brightness` and `go-to`. `help` gives the form of each, and the rules of the JSON are in
[Queries](../../../docs/CLI.md#queries). Each `query` takes `--out <file>`. Get the JSON from a headless run:

```powershell
tools/Scripts/Run.ps1 -Headless -Project samples/Samples.magic -Commands 'wait loaded', 'query domain --tags render-reference --out views.json', 'exit'
```

### Debug views and stage settings

Read a stage with `set` and `query`, in `tools/Scripts/Run.ps1 -Commands`, a script or the CLI.
`query Debug.Views.All` lists the debug views. `set Debug.Views.Shown <Gem.Name>` shows one in place of the
picture, and `set Debug.Views.Shown Final` shows the picture again. The summary of each view says what it shows. A
new debug view is a view of the gem that owns the data ([Debug views](../../../docs/RENDERING.md#debug-views)).

These settings turn off one stage. Set one with `set <setting> <off>`, or at the launch with
`-Configure <setting>=<off>`. `query settings` prints each setting.

| Setting | Off | What it turns off |
| --- | --- | --- |
| `Rendering.Shadows.MaxPointMaps` | `0` | The shadows of the point lights and the rect lights |
| `Rendering.Shadows.MaxSpotMaps` | `0` | The shadows of the spot lights |

### Verification runs

The steps are in the Verification loop of the rendering skill.

- **A shader compiles when the first run asks for it.** A failed compile logs an error with
  `are left out: <the compiler's text>`, and the passes that use the shader do not run.
- **Validation:** the setting `Rendering.Validation.Sync=true`
  ([Vulkan validation](../../../docs/DEBUGGING.md#vulkan-validation)). The `GPU:` line of the log must end with
  `validating with sync validation`. An error is a `VUID-` or a `SYNC-HAZARD-` line.
- **The light before the exposure:** `screenshot --hdr`.
- **A capture:** the recipe for the fault in [RenderDoc capture](../../../docs/DEBUGGING.md#renderdoc-capture).

### Screen-space exceptions

Light and shadow must not read only the screen. The tree holds two exceptions:

- The ambient occlusion, on the indirect light alone, within about 1 m.
- Bend's screen-space shadow of the sun (`Rendering.Shadows.ScreenSpace`), on by default. Its limit: a caster
  off the screen gives no contact shadow.

### Faults

For each fault of [FAULTS.md](rendering/FAULTS.md): the picture that shows it, and a debug view, a setting or a gem
to look at first. A view is a held view of [Views](#views). Look at each picture at full size.

| Fault | The picture that shows it | Look first at |
| --- | --- | --- |
| Light leak | `LeakRoom` and `CaveDeep` at noon, and the inside views at hour 22: the seams, the corners and the foot of each wall | `SkyOcclusion.Visibility`, `CascadedShadows.SunVisibility`, `DeferredRendering.IndirectDiffuse` |
| Too dark or too bright | The inside views and the outside views, at hours 12 and 22 | `DeferredRendering.LightingOnly`, `DeferredRendering.IndirectDiffuse` |
| The wrong light for the hour | No picture. `set Day.Hour <hour>`, then `query Rendering.Sky.Sun` | The directional lights of the domain, in `query domain` |
| Light or shadows that do not fit a room | The inside views at hours 8, 12 and 16 | `CascadedShadows.SunVisibility`, `AmbientOcclusion.Visibility`, the stage settings |
| Wrong color | The inside views, by day and by the fire | `DeferredRendering.Albedo`, then the light's color in `query Rendering.Sky.Sun` |
| Black shadows and black corners | `CabinOutside` and `CabinTrees` at noon: an open shadow beside sunlit ground | `SkyOcclusion.Visibility`, `AmbientOcclusion.Visibility`, the `Share` of the world's `Ambiance` |
| Light that changes with the camera | The frames of a turn at an inside view | The stages that read the screen or follow the camera: `AmbientOcclusion.Visibility`, `CascadedShadows.Cascades`, `SkyOcclusion.Visibility` |
| Soft or lit contact | An inside view, close up and far | `CascadedShadows.SunVisibility`, which shows the maps' shadow |
| Texel steps on the edge of a sun patch | The edge at full size, with the normal sun and with a small sun (`set sun.transform.scale '{"x":0.01,"y":0.01,"z":0.01}'`). Then the same with `Rendering.Shadows.DirectionalMapSize` at two times the value: teeth that get half as long are the texels of the map | `CascadedShadows.SunVisibility`, and `CascadedShadows.Cascades` for the cascade that holds the edge |
| A bright rim at a silhouette | Each view that the change touches | `CascadedShadows.SunVisibility` |
| Shadow acne and peter-panning | A view close up, with the sun at a grazing angle | `CascadedShadows.SunVisibility`, `CascadedShadows.Cascades` |
| Streaks and dashes in motion | The frames of a turn | `DeferredRendering.Motion`, the TemporalAntiAliasing gem |
| Shadow swim and flicker | Some frames of a still view, one after the other. The frames of a turn | `CascadedShadows.Cascades`: the cascades fit the depth of each frame |
| A shadow cut off | `CabinTrees` and `CabinOutside` | `CascadedShadows.Cascades`, `Rendering.Shadows.MaxDistance` |
| A missing shadow | The inside views | `Rendering.Shadows.MaxPointMaps`, `Rendering.Shadows.MaxSpotMaps`, `IsShadowless` of the light or the renderer, the limit of four lights below |
| Grain, blotches and fireflies | A flat wall of an inside view | `AmbientOcclusion.Visibility` |
| Noise at the screen's edges | The frames of a turn | The TemporalAntiAliasing gem: the count of the frames of its history |
| Smearing and ghosting | The frames of a turn past a bright window | `DeferredRendering.Motion`: a surface that writes no motion leaves a trail |
| Slow settle, or light that holds after a change | The frames after a turn stops, and after `set Day.Hour <hour>` | The TemporalAntiAliasing gem, then the filter of the Sky gem, which runs when the sky changes |
| Reflections that look off | `CabinSurfaces` and `CabinSurfacesClose` | The room light fill below, and Core's `Reflection` |
| Banding, shimmer and aliasing far away | Each view, still and in motion | The TemporalAntiAliasing gem, `Rendering.DetailTolerance` |
| Impostors and far geometry | `CabinTrees`, still and in motion | `Impostors.Renderer`, `Rendering.DetailTolerance` |
| Faceted or wrong light on a mesh | A view of the mesh, close up | `DeferredRendering.Normal` |
| Resource warnings | No picture. The log of the run | The first warning or error of the log |
| A validation error or sync hazard | No picture. A run of its own with sync validation ([Verification runs](#verification-runs)) | The reads and writes that the pass declares |
| Floating or sunk objects | A picture at ground level at a tree's base, from `CabinTrees` | The place of the entity in `query domain` |

### Known open limits

- No gem makes bounce light (SkyOcclusion). A closed room gets no light of the sky through its windows. The light
  that a surface gives off lights no other surface.
- A surface in the range of more than four lights with shadow maps takes no shadow of the fifth and later ones
  (ShadowMaps).
- The sun's shadow has the same soft edge at each distance from its caster, so the shadow of a far tree is too
  sharp (CascadedShadows).
- An edge of a sun patch in the second cascade shows the texels of its map as small teeth. In the first cascade,
  the teeth show only with a small sun (CascadedShadows).
- Where the sky is hidden, a smooth surface reflects the room light fill, which has no shape of the room
  (DeferredRendering).
- A transparent surface writes no depth and no motion, so its history can smear (TemporalAntiAliasing).
- Magic draws a window pane clear where its `Glass` material asks for a frosted pane.
