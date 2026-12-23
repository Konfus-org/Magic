# Handoff: `feature/editor-bridge`

This file passes the open work on `feature/editor-bridge` to a new session. Delete it in the cleanup pass, before
the merge. Read `AGENTS.md` first: its rules apply to all that follows.

## State

- Root branch: `feature/editor-bridge`. Merge target: `dev`. QA size: Big.
- The last commit that passes the fast check is `67b8ceb7` (310 tests, Build, Headless).
- The commit after it adds tests that are not complete. See "Open problem" below. Fix that first.
- Nothing is merged. The merge needs the user's yes in the chat to the question of the finish skill.

## What is done

Round 3 of the user's review had two parts. The user approved the plan of both.

- **Part 1, the refactors: done.** Slices 1 to 11, `48935ec8` to `962360ba`.
- **Part 2, the unit tests: in progress.**

| Slice | State | Commit |
| --- | --- | --- |
| T0 Test support (`tests/Magic.Testing`) | Done | `c8c5e571` |
| T1 Gems | Done | `bb06582c` |
| T2 Assets | Done | `37d5a6bb` |
| T3 Scripts and components | Done | `ae0b3383`, `67b8ceb7` |
| T4 Code and project | In progress | the last commit |
| T5 Main loop | Open | |
| T6 Settings | Open | |
| T7 Rendering | Open | |
| T8 World and ECS | Open | |
| T9 CLI | Open | |

## Open problem (T4)

`CodeLoadContext` makes an `AssemblyDependencyResolver` in its constructor. The resolver needs the file of the gem
on the real disk. The tests write each gem to `MemoryFileSystem`, so the constructor throws.

- 28 tests of `Host/Development/GemRegistryTests.cs` and `AssembliesTests.cs` fail on a clean build.
- The 4 registry tests of `c8c5e571` passed only because `Build/bin/Debug/Tests/Magic.Core.Tests/Gems/` held gem
  files of an older test run (`Lender`, `Borrower`, `Absent`, `Orphan`, `Parted`). On a clean build they fail too.
  The status of T0 said that no such folders were left. That was wrong.
- `ProjectTests.cs` passes.

Recommended fix: make the resolver on first use, in the two methods that ask it (`Load` for a private dependency,
`LoadUnmanagedDll`). A gem with no dependency of its own then needs no file on the disk. This changes production
code, so tell the user in the status. It adds no member, no interface and no visibility. If the user refuses it,
the plan says: test the registry with what can be tested and report what is not covered.

After the fix, run the tests on a clean `Build/bin/Debug/Tests` folder, then the fast check, then commit.

## The open test slices

Rules: `docs/TESTS.md`. One class for each file, one behaviour for each test, no start values, no log text, fakes
only at the edge, no disk, network or clock. Time is tested only where the class gets the time as an argument. Add
no clock interface and no production member for a test. The test of a gem is in its own project
`Magic.<Gem>.Tests`.

| Slice | Project and folder | Behaviours |
| --- | --- | --- |
| T4 Code and project | `Magic.Core.Tests/Projects`, `Host` | `Project.Read`, the code path, gem lookup and order, load, a second load after a change, unload. |
| T5 Main loop | `Magic.Core.Tests/Host`, root | `Run`: first frame, fixed steps and their limit, pause and time scale, the exit codes, restart, shutdown. `FrameClock`, `FixedSteps`, `App`, `Threads`, `Config`, `Log`. |
| T6 Settings | `Magic.Core.Tests/Projects` and beside each type | The store: register, set, reset, save only what differs, `[Restart]`, `[NotSaved]`, unknown keys, a clash. The types with logic: `UpscalingSettings`, `OutputSettings`, `TextureSettings`, `DebugViews`. |
| T7 Rendering | `Magic.Core.Tests/Graphics` | `GpuResourceCache`: load, reload keeps the old value, the old value is freed, failed then ready, unused goes after the keep time. `Resources`: an unused resource goes after 3 frames, `GetState`. `GpuTextures`, `GpuMeshes`, `GpuMaterials`, `GpuFailures`, `RangeAllocator`, `PositionGrid`. |
| T8 World and ECS | `Magic.Core.Tests/Worlds`; `Magic.ArchEcs.Tests` | World: open, replace, the loading hooks in order, save and restore, flush. The ECS: create, destroy, add, remove, queries, chunks. |
| T9 CLI | `Magic.Cli.Tests`; `Magic.Core.Tests/CommandLine`; `Magic.SaveFiles.Tests` | Each command of the gem (21), Core's 5, `save` and `load`, the merge of one command group from two gems, a bad argument. |

`EventCoordinator`, `BuildCache` and `CliCommands` get their tests in the slice of their area.

Not in this effort: tests of the Bridge gem. `Physics`, `Contacts`, `Sound`, `Audio`, `Font` and `Curve` have no
user in a gem or a sample.

### Test support that exists

- `MemoryFileSystem`: the disk in memory. Each write is newer than the one before it.
- `FakeGraphicsApi`: the GPU.
- `TestRun`: one run of Magic with Core's real parts and the gems that the test registers. The thread that makes it
  is each engine thread. `Wait(task)` and `UpdateUntil(done)` run what is posted to the engine threads.
  `WriteAsset<T>(name, id, text)` writes a file with its sidecar and reloads it.
- A test project that starts a run has a `Serial.cs`, so its tests run one at a time.
- A new test project: add it to `src/Magic.slnx`, copy the csproj of `tests/Magic.ScriptStreamer.Tests`, and give
  the gem `InternalsVisibleTo` when the tests need its internals.

## New requests from the user (not planned, not approved)

The user gave these when the work passed to the new session. They are a new, large scope. Start with the kickoff
skill, write a plan, and get the user's yes before the first edit.

> The asset database, we have Assets seems like a redundancy or unnecessary abstraction, then there is 'AssetLoads'
> too. How can the asset pipeline be simplified. Can this pipeline be simplified? Can things be merged? Reduce code
> and complexity?
> Look over other pipelines too and see if they too can be simplified. Remember simple linear pipelines and data
> flow. Reduce code and complexity AGGRESSIVELY. This must be a solid foundation.
> Review and cleanup shaders too.
> For foliage there should be a dedicated foliage shader. Don't have things hamfisted into one mega shader. Clean it
> up, break things out into different types of surfaces. Optimize where you see opportunity.
> Ensure the codebase comes across as written by one author, it is consistent, it is simple, it is SOLID and has no
> redundancies or inconsistencies.
> /simplify /cleanup

The user added this after the first message:

> I would also like that tests do not need to prefix magic in their folder name, its obvious, tests should mirror
> the folder structure of the src, tests for a thing going in the associated mirrored place.

Points for the plan:

- **Test layout.** Today the test projects are `tests/Magic.Core.Tests`, `tests/Magic.ScriptStreamer.Tests`,
  `tests/Magic.CSharpScripting.Tests` and `tests/Magic.Testing`, and the tests of the host are in
  `tests/Magic.Core.Tests/Host`. The user wants `tests/` to mirror `src/` with no `Magic.` prefix, for example
  `tests/Core`, `tests/Host` and `tests/Gems/ScriptStreamer`. The move changes `src/Magic.slnx`, each
  `InternalsVisibleTo`, `docs/TESTS.md` ("Test projects") and the validation scripts if they name a test folder. Ask
  the user if the assembly names keep `Magic.` (the `InternalsVisibleTo` names use them). Do this move before the
  open test slices, so the new tests go to the right place.

- **Order.** The asset pipeline has tests from T2: `AssetsTests`, `AssetLoadsTests`, `AssetDatabaseTests`,
  `AssetIndexTests`, `AssetDirectoryTests`. A merge of `Assets`, `AssetDatabase` and `AssetLoads` changes or removes
  them. T7 and T8 test classes that the review of the other pipelines can change. Recommendation: simplify a
  pipeline first, then write or move its tests. Ask the user.
- **Shaders need a GPU.** A change to a `.slang` file needs a screenshot check (the rendering skill, and
  `docs/SHADER_STANDARDS.md`). A session with no GPU and no window cannot make it. Say in the plan which checks are
  left for the user.
- **Hard to reverse.** A split of the surface shader changes the material format and the public shader modules.
  That needs the user's yes (Decisions).
- `/simplify` and `/cleanup` are the simplify skill and the cleanup skill. Run them on the result.

## What a session on another machine cannot do

- The Wizard conformance check: it needs the Wizard repository beside Magic.
- The owner `restart` check: it used a small program in a local scratch folder.
- A run with a window, a screenshot, a GPU reload check.
- The helper scripts of the last session (`build.sh`, `ed.py`). Use `tools/Scripts/Validate.ps1` in their place:
  `-Only Build,Test,Headless` is the fast check, `-Only Test` runs the tests.

Leave each check that cannot run for the human QA sheet, and say so.

## When no approved slice is left

Ask the user if the branch can finish. At "finish", follow the finish skill: the cleanup pass, QA with the `qa`
subagent until `VERDICT: PASS`, the full validation, the summary with the human QA sheet, the user's review, then the
merge question. Do not merge without the user's yes in the chat.

Human QA sheet, so far: Wizard `console/run`, a restart over the protocol, the sample domains, the asset and GPU
reloads (material, texture, model, shader module, shader default), the changed setting keys, the cover fades, the
FPS line and the `View:` line, the crash folder, `query log`.

## To report in the final summary

### Where the work differs from the text of the plan

- **Slice 1:** The settle limit keeps a time limit and a frame limit. The time of the world starts 1 to 2 frames
  before a fade-out. A headless run with entities also runs the hide and show hooks.
- **Slice 2:** `Run.Play` gives the saved world through a `ref` argument. `app.Start()` runs before the project is
  read. The render thread ends before the world is saved.
- **Slice 3:** Core has two descriptions, `Core` and `Rendering`. A failed part of either is fatal. A gem must
  provide `IEcs` and `ISaveSerializer` as the interfaces. The `LateUpdate` hook of `Rendering` publishes the world.
  The cache sweep starts after the gems are made.
- **Slice 4:** New public `GpuState.Reloading` and `GpuStateExtensions.IsUsable`. `Resources.GetState(ulong)` has
  no caller.
- **Slice 5:** A log sink part is disposed after each other part of the run.
- **Slice 6:** The domain digest changed one time. `Assets.GetDependencies` reads the loads.
- **Slice 7:** The crash file holds the process id, not the log path. ErrorReport needs FileLog. `query log` exists
  only with FileLog. The minidump goes to `Crashes/`. Public API changes in `Folders` and `LogFile.Path`.
- **Slice 8:** The namespace of the Cli gem stays `Magic.CommandLine`.
- **Slice 9:** `IWorldClock` became `IWorldSettings` (keys `World.SettleLimitSec` and `World.SettleLimitFrames`, not
  saved). `PacingSettings` (`Scripts.Pacing.*`). The palette step is worked out on the CPU. Too many overrides fail
  to read.
- **Slice 10:** Settings category `Debug.Tools`. `IsCounterShown` is `[NotSaved]`, with a default that differs
  under `#if DEBUG`. The VS project template was not changed. The doc of the gem is in `docs/DEBUGGING.md`.
- **Slice 11:** A generated asset whose source changes during the load fails with "`<source>` changed while it
  loaded". A render registration must name the types of the step (public API). `IProgress<LoadProgress>` is no
  longer a service. A render texture that fails on the GPU gives Failed, not Loading. `Subscriptions` and one
  `FixedUpdate` overload are removed (public API).
- **Part 2:** The tests of Core and of each project that starts a run run one at a time. The registry tests read
  the reference assemblies of the framework from the disk to compile test gems. Test names are sentences in
  PascalCase, as the older tests; `docs/TESTS.md` shows an example with underscores. Two asset tests and one code
  loader test call `GC.Collect()`. `TestRun.Wait` has one justified suppression of VSTHRD002. `TestRun.UpdateUntil`
  has a limit of 10,000 frames.

### Findings

- The installed `dotnet new` templates of the machine are stale: run `tools/VS Templates/InstallTemplates.ps1`
  after the merge.
- `.gitignore`, comment lines 12 and 13, name old `Project.Logs` members.
- A JSON value cannot be typed in a CLI line.
- A screenshot never holds the debug UI.
- A `screenshot` command followed at once by `exit` is lost.
- The settle step of the samples is at the 5 s limit (5.0 to 5.6 s), also before slice 11.
- No sample uses a render texture, so `405b6aa7` had no window check.
- Lines of Part 1: about 1,149 fewer, against 1,500 planned.
- The Bridge no longer loads the Cli gem. Core has new public API for the CLI.
