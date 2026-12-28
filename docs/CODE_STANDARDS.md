# Code Standards

The rules for C# and build files in Magic. [Shader Standards](SHADER_STANDARDS.md) has the rules for Slang.
`.editorconfig` and the `BannedSymbols` files enforce the rules that a tool can check. `BannedSymbols.Reflection.txt`
holds Core, the gems and project code to no reflection. The host's development loader is the one exception.
The tests use no reflection too ([Tests](TESTS.md#what-a-test-covers)). A value that the build knows, such as a folder
or a version tag, comes as a constant in `BuildInfo` (`MagicBuildInfo` items), not from an assembly's attributes. This
page has the other rules. New code follows these rules. Old code changes to follow them when you change it.

Each warning fails the build. The exceptions are the warnings of unused code and of unreachable code, which stay
warnings (`Directory.Build.props`).

## How we write code

Write the engine as data that flows through functions, not as objects that call each other. Everything is one of four
things:

- **Data:** plain values, such as `Domain` and `Prefab`.
- **Databases:** one place that holds state and does little else, such as the assets' database and the ECS's columns.
- **Services:** what you call, such as `world.Create` and `assets.Find`.
- **Steps:** work done in an order, as named methods that take values and return values. `Program` and
  `AssetIndex.Create` read this way.

- **Direct calls, not webs.** Data moves from A to B to C, and the whole flow reads from top to bottom in one place.
  Call a thing by its name, so that go-to-definition and a stack trace lead to it. No events that fire into handlers
  that fire more events.
- **Stateless by default.** A function takes what it needs and returns a result.
- **No static mutable state.** What a run holds is a part of the run. What the process holds is made one time by the
  host and passed down. A static field holds only a value that nothing changes after its initializer.
- **Functions over objects.** Records, plain data and static functions. No objects that guard their own fields.
- **Composition over inheritance.** If you use inheritance, keep it shallow.
- **Shallow.** Flat methods, flat folders, short call chains.

[Simplest First](../tools/Agents/skills/cleanup/SKILL.md#simplest-first) has the rules that keep a change small.

## Ground rules

- When two places do the same thing, one function does it.
- Delete dead code. Do not comment it out. No unused private or internal member, parameter or overload.
- Use a known pattern only for the problem it solves, and name it in a comment (a pool, a fold).
- Code that implements a published or shipped method (a paper, a talk, another engine's technique, a reference
  implementation) names its source in the summary or comment above it: the author or project, the title, the
  version or commit, and a link. A value that comes from a source names it the same way. A port also follows the
  port rule of the [Shader Standards](SHADER_STANDARDS.md) and lists the source in the gem's `THIRD-PARTY-NOTICES.md`.
- These rules come first, then .NET's Framework Design Guidelines. Use current C# and .NET. Use one word for one thing
  in all the code base.
- Managed dependencies come from NuGet. A package with a high or critical vulnerability, direct or transitive, fails
  the restore.
- Build a native library from source, or download it as its author publishes it. No third-party wrapper, package,
  binary or copied code. Write a binding by hand only where the generator cannot, and say so in the gem's docs.
- No keys, tokens or passwords in code, configuration or workflows. CI reads its own from the repository's secrets.

## Gems, hooks and services

- A gem is a `public static class Registration` in the namespace of its folder, in `Registration.cs`, with
  `Register(GemDescription gem)`, and its parts. The build finds it by its name and writes the code that calls it.
- `Register` says in plain code what the gem adds. It only describes: it holds no state, and nothing makes it. A
  published game is one program that cannot search its gems, so nothing is found by reflection:
  - `Json`, `Settings`, `Asset`, `Component` and `Script` give data, and need no part. For a script
    whose constructor takes parts, `Script` takes the function that makes a copy.
  - `Provides<T>` makes a part from what it takes, with `services.Get<T>()`, or `services.Find<T>()` for an optional
    part. Core and the other gems get the part as `T`. Core also uses a part for what it is: it reads or writes
    assets, writes the log, or hooks into a save or a change of the world.
  - `Update`, `FixedUpdate`, `LateUpdate` and `Render` name what runs each frame. `Command` gives a CLI command,
    and `DebugView` gives a debug view.
- A part is a class that does one job, and it holds the gem's state for one run. Core makes it one time, after the
  parts that it asks for, and disposes the parts in the reverse order at the end of the run. A gem that keeps
  nothing gives a static method to a hook, and has no part.
- Name a part for its interface: `Renderer`, `Ecs`, `Window`, `Input`, `Clipboard`, `Platform`, `GraphicsApi`,
  `ShaderCompiler`, `DebugUI`, `Importer`, `Exporter`. A part is `internal`: only its gem makes it. Its constructor
  takes everything that the part depends on: Core's services and other parts. Provide a part as its class, and also as
  an interface when Core or another gem uses it through one. Parts that share native state take one shared part from
  the services.
- The hooks `Update`, `FixedUpdate` and `LateUpdate` run in that order on the game thread. The hooks of one kind run
  over the gems in the order that the project lists them, and in a gem in the order of its calls. The render steps
  run on the render thread, each after the steps that make its inputs.
- The platform thread is the first thread of the process. The part that implements `IPlatform` gets the events of
  the OS on it, and gives the game thread the input from them as data.
- A gem's `Renderer` records its passes into the render graph of the frame ([Rendering](RENDERING.md#steps)). Each
  of its steps is a method with a name for what the step does. The method has the form that fits the step:
  - `Renders` takes nothing from other gems and makes nothing for them.
  - `RendersFrom<TInput>` takes their output.
  - `RendersInto<TOutput>` makes its own output.
  - `Renders<TInput, TOutput>` does both.
- `Register` names each step with one `Render` call, which gives the method: `static part => part.RenderLight`. An
  input is one output of another gem, or a record of such outputs that the call builds from `StepInputs`, so Core
  binds no step by reflection. An output is one type, made for the gems that take it.
- Gems pass what they draw to one another as the data of these steps. They never pass it through a gem in a
  constructor.
- A step that runs one time for each view keeps what it holds for a view by the view of its frame.
- A `LateUpdate` hook of `Renderer` publishes what `Render` draws, as data. `Renderer` owns the hand-off. The newest
  value goes through a `Mailbox<T>`, and what must not be lost goes through a `Channel<T>`.
- `Render` reads the gem's settings directly. Core writes them one member at a time, so a frame can see one old
  member and one new member.
- A gem implements the hooks that it needs. If a gem throws in `Update`, `FixedUpdate` or `LateUpdate`, Core logs it,
  and the gem leaves those hooks. If a gem throws in `Render`, that is a failure in the picture, and Core runs it
  again after a pause.
- Where Core needs something from a gem, a part implements an interface, the gem's `Register` names the part, and
  Core calls it, as with `IEcs` and `IAssetImporter<T>`. Add one when a gem first needs it.
- A gem that keeps something for each entity compares what it holds with the entities each frame. It adds what came
  and drops what went, as the renderer does. A gem can also need to do work when the world is replaced: drop what it
  built up, make ready what comes, or settle what it draws of the new world. Such a gem has a part that implements
  `IHookIntoDomainLoading`, and gives it with `Provides`. The world awaits that part while the
  loading screen or the cover shows.
- `Program` is the frame loop and the entry point of a run: start there to read the order of a frame. What a run
  makes is new for that run. A restart keeps only the world and the settings of the gems.
- A service starts in its constructor and ends in `Dispose`, not with paired start and stop calls. A step is a method.
  A class of its own is for a large piece of work.
- A change is a call on `World`.
- A method that needs the game thread after an await of its own steps onto it with
  `await threads.Enter(EngineThread.Game)`. Nothing else moves it to that thread.
- Gems talk through message structs. Each message is an `IEvent`. Publish one from any thread, and every gem reads it
  in the next frame from `frame.Events`, in load order. If a gem sets `IsHandled` on one, the gems after it do not get
  it.
- Async work that a hook starts arrives in a later frame, by a message. A gem that needs slow setup starts it in its
  constructor and reads the result in a hook.
- `Dispose` frees what the gem started, when none of its work still runs on a worker.
- A gem's csproj states its `Description`, `Version` and `Authors`. Nothing else does.
- A value that a player, game or developer would tune is a member of its gem's settings. It is never a const, a
  `#if DEBUG` choice, a toggle on a key or a CLI string. The settings are a `sealed class` with settable
  properties, and a default and a doc comment for each property. `[Restart]` marks a property that the gem reads only
  when it is made, and `[NotSaved]` marks one that the settings file does not keep. `Register` provides the settings
  and gives the category of their keys, with `Settings(JsonTypes.Default.GemSettings, "Category")`: the generated
  JSON type is the declaration, so a type that the JSON context does not list does not compile. A part takes the
  settings in its constructor. Core changes a member on that same object. Game code takes the settings class of the
  gem from the services, and sets its properties. The CLI and tools use the key, as `Rendering.DetailTolerance`.
- The category of a setting is its subject, not its gem: `Rendering`, `Window`, `Input`, `World`, `Scripts` or `Debug`.
  A group of settings about one feature has a category under its subject, as `Rendering.Shadows`, and a property does
  not repeat the words of its category. The code of a project names its own subjects, as `Day` of the samples.
- A setting that turns a feature on is `Enabled` in the category of the feature, as `Rendering.Validation.Enabled`.
  When the feature has no category of its own, the setting has the name of the feature, as `Rendering.VSync`. Each
  other boolean setting is `Is<Adjective>`, as `Window.IsResizable`.
- Gems can depend on each other and reference one another. A gem throws when a dependency that it needs is not there.
  A gem stays swappable only for the gems that use it through Core's interfaces alone.
- A component is an unmanaged struct with public fields that implements `IComponent`, and members for what follows from
  those fields. A gem declares each of its components with `Component(JsonTypes.Default.Spin)` in `Register`, so that a
  file can name it.
- Work over many entities is a system: a function over chunks that a gem calls from a hook, on its own thread. It
  reads through `IEcs.Query` and writes through `IEcs.Mutate`.
- A game is its assets and scripts, never a gem.

## Async

- Anything that can take longer than a frame has this shape, with no defaults:

  ```csharp
  Task<Result<T>> NameAsync(/* inputs */, IProgress<LoadProgress>? progress, CancellationToken cancel);
  ```

  Drop `progress` when there is nothing to count, and `cancel` when nothing in it can stop. You can report progress
  from any thread. Never report less than the last time for the same work.

- A method that returns `Task` or `ValueTask` ends in `Async`, also a private method. No other method ends in `Async`.
  A test is the exception: nothing calls it, and its name is a sentence ([Tests](TESTS.md)).
  Its synchronous twin drops the suffix and is written synchronously, never as a wait on the async one.
- Every `await` has `.ConfigureAwait(false)`. The exceptions are `await threads.Enter(...)`, which has none, and the
  awaits in tests.
- Await every task, keep it to check later, or call `.FireAndForget(log)`, which logs its failure. Never drop it or
  discard it with `_ =`. No `async void`.
- Cancellation ends the task with `OperationCanceledException`, never a failed `Result`.
- Nothing blocks the game or render thread: no `.Result`, `.Wait()` or `.GetAwaiter().GetResult()`, and no wait on
  the other engine thread. Two waits are permitted, each with a comment that says so:
  - A wait at a boundary where every thread that it can hold up has ended.
  - Core's game thread waits at the end of a frame until the render thread has taken that frame to draw it.

  The render thread never waits for the game thread. The platform thread waits on the OS for its next event.
- A worker gives an engine thread data: a message, a `Channel<T>` or a value written whole. No locks on collections
  that two threads share.
- Background work is a task. `Threads` is for the engine's own threads. A part can own a thread only when a native
  library ties its state to the thread that made it: a task can run on any thread, where that state is not valid.
- A timeout is the caller's, through a linked token source.

## Failures and null

- Return a `Result` for anything that content or the machine can break: I/O, import, compile, readback.
- The host makes the one `Log`. A class that logs takes it in its constructor, a gem's part from
  `services.Get<Log>()`, and a static function takes it as its last parameter, with only a `CancellationToken`
  after it. No static field or property gives it. When a small function would take it only to say that it failed,
  return a `Result`, and let the caller log it.
- Broken content logs with `log.Error` and shows a visible stand-in. It never stops the frame. What still works, but
  worse, logs with `log.Warn`.
- A step of `Render` that can't draw returns for this frame and tries again in the next. It reports only a failure
  of its own, never logs the failure itself and never stops for the run
  ([Failures](DEBUGGING.md#report-a-failure-from-a-gem)).
- Throw only for a programmer's mistake or a gem that can't exist (no GPU): `ArgumentException`,
  `InvalidOperationException` or `NotSupportedException`, never `Exception` itself. Use the throw helpers
  (`ArgumentNullException.ThrowIfNull`, `ObjectDisposedException.ThrowIf` and their siblings).
- Never catch and drop. Log what you catch with what failed and on what, or `throw;`. Catch `Exception` only where one
  failure must not stop the run (a gem's hook, an importer, a forgotten task). In other places, catch what you expect
  or filter with `when`.
- A log line says what happened and to what, once. Anything that repeats every frame is `log.Verbose` or a metric.
- `Assert` is for impossible state. The host makes it, and a class takes it as it takes the log. It ends the
  process with a crash file, or with the crash on standard error when the file cannot be written.
- No null-forgiving `!` (MG0002). It and every nullable warning fail the build. Do not make a value nullable when it is
  always there: pass it in, make it `required`, or group the optional parts into one object.
- Handle a missing value where you read it, with a guard clause, `is not { } value`, `??` or a `throw` that says what
  is missing. `[MemberNotNullWhen]` and `[MaybeNullWhen]` tell the compiler what a check proves.

## Performance

- Outside the frame loop, write the simple version first. Optimize only after you measure.
- Measure in an `Optimize` build. The one exception is `tools/Scripts/FrameBudget.ps1`, which also holds a budget for
  a `Debug` build.
- Nothing that runs every frame uses LINQ, closures or string formatting. Use plain loops and delegates made once.
- Pass `Span<T>` and `ReadOnlySpan<T>`, not array slices. A type that must stay on the stack is a `ref struct`.
- Return `ValueTask` from a method that usually finishes synchronously.
- Call frequent native functions through function pointers (`delegate*`).

## Structure

### Visibility

- Public is for what a gem or game script uses, also when nothing calls it yet. Everything else is `internal` or
  private. Host plumbing is never public. Of the code that makes the gems, a gem sees only what its `Register` calls.
- A type that only one gem uses lives in that gem, internal. Core holds the types that gems share.
- Add an interface only to swap a gem or to reach outside the process (disk, GPU, window).
- No type that only forwards calls to another.

### Classes

- A class is `sealed` by default. It is `abstract` or `static` when that is its job. Open a class only when a subclass
  needs it.
- A class that owns something to dispose derives from Core's `Disposable`. It calls `Track` on each disposable that it
  owns and on each cleanup callback, in the order it makes them. `Disposable` runs them last first.
- A disposable class disposes each disposable field or property that it makes with `new` (MG0003). In a
  `Disposable`, the class passes the member to `Track`, or disposes it in a `Track` callback or in `OnDispose`.
  Another class disposes it in `Dispose` or `DisposeAsync`, or in a method of its own that these call. MG0003
  replaces CA2213, which does not see `Track`.
- Override `OnDispose()` only for cleanup that `Track` cannot express, such as a wait or a teardown in a fixed
  order. It runs one time, before the tracked members are disposed.
- A struct that holds a disposable, such as `Subscription`, does not derive from `Disposable`.

### Folders and files

- A namespace is the project's root namespace (`Magic` for Core and the host, `Magic.<Name>` otherwise) plus its
  folders.
- Core is one project, the API that the gems compile against. Each type goes in the folder of its area. A new area
  is a new folder, never a new project.
- The host is the `Magic` program. A gem never references it.
- A folder exists only when it holds something. Split a big folder into a subfolder for each area. Never name a
  subfolder like a type in it.
- `Resources/` is a reserved folder: the engine loads the assets of a gem from the `Resources/` of the gem, and the
  assets that every project can use from the `Resources/` of Core.
- Name a file for its main type. Small types that belong with it can share the file.
- Extension members are for a type that the project doesn't own, or for an interface. Anything else is a member of its
  type. They go in `extension(T x) { }` blocks in an `XExtensions` class. Related types share one class. Where an
  analyzer refuses a member in such a block, write it as a `this` method, with a comment that names the rule.

### Assets

- An asset type holds what its users read: plain data, properties only, no JSON attributes, no file details, no I/O.
  Separate code reads it.
- An asset type that gems share is Core's. One that only a gem reads is that gem's, and its `Register` declares it
  with `Asset<T>()`.
- To read a file format is the one job of its importer, and to write one is the one job of its exporter. Anything else
  known about an asset, also its `.meta` file, is Core's.
- What a gem makes from each asset of a type, such as the levels of detail of a model, is an
  `IAssetGenerator<T, TMade>` with no tag, which the gem provides as a part. It runs when the asset is imported, so
  `bake` runs every one on every asset. What it made is an asset in `AssetCache`, which the gem loads with
  `Assets.GetGenerated(source)`.
- Assets that a gem makes from a source asset and that other things refer to, such as the sections of a terrain, come
  from an `IAssetGenerator<T, TMade>` that the gem provides as a part. It makes them from each asset whose `.meta`
  has its tag, as in `"tags": ["terrain"]`. `Assets.GetGenerated` gives the handle of one, by its source, the tag and
  a name. It loads, is cached and is let go as any asset. A generated asset has its source's tags, so it can be the
  source of another one.
- When two gems share generated assets, Core holds the tag and the form of the name, so that neither gem knows the
  other.
- The import settings of an asset type are one `sealed record`, such as `TextureImport`, that the type names in its
  static `ImportSettings`. Each default is the initializer of its property and is nowhere else. Core reads the record
  from the `.meta`, and the importer takes it with `file.Import<TextureImport>()`. A key that the record does not have
  is an error.
- A key that the file must have is `required { get; init; }`. One with a default is `{ get; init; }`, with the default
  as its initializer and nowhere else. What code sets, not the file, has no public setter.
- Read and write all JSON with Core's one dialect, the `JsonDialect` that the caller or the services give. No options
  for each type, and no static one: which types it reads depends on the gems of the run.
- A default asset, when its type has one, is found by convention, never by a path in code or settings.
- Refer to an asset by its typed handle, never a path, except in code that starts from a name.
- A "nothing" value is a static `None` on its type. The fallback of an implementation lives once in that
  implementation, never on a Core type.

## Style

CSharpier decides the layout from `.editorconfig`: each line break, indent and blank line. A local build formats the
files, and `Validate.ps1` refuses a file that CSharpier would change. The [analyzers](TOOLS.md#analyzers) check the
rules below that no built-in rule checks.

### Type layout

- The members of a type go in order of their kind, with fields first and nested types last. MG0001 checks the order
  and `Format.ps1` puts members in it. The code of MG0001 has the exact order.

### Methods

- A method reads from top to bottom: guard clauses, setup with `using` declarations, the main path kept flat with
  early `continue` and `return`, the result, then local functions.
- A method can be long when it is one flow. Split it into sections under short comments, not into short methods
  with one caller. A step becomes a method of its own when a second caller needs it, when its name tells the reader
  what a long step does, or when it keeps the flow from nesting three deep. A method that is one big `switch` stays
  whole.
- Nothing nests three deep: use a guard clause, an early `continue`, or a method named for the step.
- Two values: `?:`. More: a switch expression or early returns. Never a `?:` inside a `?:`.
- A one-statement body uses `=>`, which ends its line when the body wraps. Use a primary
  constructor also when a field initializer computes a value from its parameters. A constructor is explicit only when
  its body must run statements, such as a check or a call.
- One-statement `if` and `else` bodies have no braces and go on the line below. Longer bodies, wrapped conditions
  and every loop have braces. Each branch decides for itself. A blank line goes before `return`, `continue`, `break`
  or `throw`, unless it opens its block.

### API shape

Write plain statements first. Use one of these shapes where it makes the call site shorter and plainer. Pick the shape
by what the caller does:

| The caller | Shape | How |
| --- | --- | --- |
| Describes what must exist: settings, a description, an asset | Declarative | Plain data set in an object initializer, `required { get; init; }` for what must be given and `with` for a changed copy. The default. |
| Changes a value in a known order | Steps | Named methods that take a value and return one, called in order and assigned. |
| Says what it wants in one sentence, such as a query or a chain of setup | Fluent | Each method returns its receiver, or a struct's new value, so the chain reads as `subject.Verb(x).Verb(y)`. |
| Builds what is valid only once complete, over many calls or across members | Builder | Calls collect into the builder, and `Build()` checks them and returns the finished, immutable value. Only where an initializer with `required` can't express it. |

- A description whose few values are always given takes them in a constructor, as `new("Shadow mask", bytes)`. An
  initializer sets the rest: `new("Fog", width, height, format) { Depth = slices }`.
- No `Pipe`, `Cascade`, `Then` or other method that only calls the function it is given. Assign each step, and set
  members in an initializer or as statements:

  ```csharp
  state = Integrate(state, stepSec);
  state = ResolveContacts(state);
  ```

- In the frame loop, work over many values is a system that changes chunks in place through spans, never a chain
  that returns new copies ([Performance](#performance)).

### Naming

- A name reads well as `Class.Member(arguments)`: `FileSystem.ReadLines(path)`, `App.Exit()`. Put the action
  first and the subject second (`ReadDomain`). Name what it acts on, also if the name gets longer. If a name doesn't
  make sense without its summary (`Process()`, `_scratch`), rename it.
- Each verb means one thing:
  - `Get` never fails, but can return null when there is nothing.
  - `Find` searches and can find nothing.
  - `Try` returns whether it worked, with the result in an `out` or a `Result`. `TryGet` is a lookup that can fail.
  - `Create` brings something new into being, never `Make`. `To` converts. `Parse` and `Format` do what they say.
  - `Register` gives something to a service and returns the `Subscription` that takes it back. `Add` and `Remove`
    belong to collections.
  - `Is`, `Has` and `Can` return a bool.
- Pipelines and entry points keep general verbs: `Run`, `Start`.
- A method that returns a value is never a bare noun (`Amount`, `RowOf`).
- A number that is a time ends in its unit (`FixedStepSec`, `_settleMs`). A `TimeSpan` doesn't (`_settleTime`).
- No single-letter names except loop counters, `x`/`y`/`z` and formula coefficients. `ctx`, `sb`, `dt` and `ex` are
  permitted. A local keeps one meaning and never shadows a type.
- A reusable buffer has one purpose and is named for it.
- Keep .NET's idioms: static factories (`Result.Success`) and the shapes in [API shape](#api-shape).

### Comments

- When to write a comment, and what it says, is in the
  [ste-docs skill](../tools/Agents/skills/ste-docs/SKILL.md#code-comments).
- A `<summary>` is one sentence that says what the member is for. A `<remarks>` or a `//` comment says why.
  `<summary>` and `</summary>` go on their own lines.
- A `//` comment above a block covers the block down to the next blank line.
- Code that has its shape for a tool, such as a method kept apart so that an analyzer gives no false report, says so
  in a comment that names the tool.
- No divider comments and no `#region`.

## Cross platform

All code runs on Windows, Linux and macOS.

- **Paths.** Build them with `IFileSystem.Combine` and split them with `IFileSystem.GetParent`. Never touch
  separators. `Path.GetExtension`, `Path.GetFileName*` and `Path.ChangeExtension` are permitted. No drive letters,
  absolute paths or checks for `..`. An asset path starts with the root of its asset directory and uses `/`. Only
  `Assets` turns it into an OS path.
- **Case.** File names in code, assets, `#include`s, csproj and `.meta` files match the disk exactly. Two files never
  differ only by case.
- **Disk.** All disk access goes through `IFileSystem`, never `File` or `Directory`. Only the `Debugging` folder of
  Core is exempt. Engine output goes next to Magic in a folder for each kind (`Logs`, `Screenshots`), never a temp,
  home or AppData path. The exceptions are the cache, the error reports under `Magic/Error Reports`, and the settings
  and saves of each project under `Magic/<project>` in the user's local application data. Treat a file watch event
  as "something changed here": collect the events in one place and check what exists.
- **Text.** Write files and generated shader source with `\n`, never `Environment.NewLine`, as UTF-8 without a BOM.
  Accept `\r\n` and a BOM when you read. Parse and format numbers and dates culture-invariantly.
- **Platform code.** No OS APIs in Core: no P/Invoke, registry, `.exe`/`.so`/`.dylib` names or `OperatingSystem.Is*`.
  Platform code lives in a gem behind a Core interface, guarded by `OperatingSystem.IsWindows()` and its siblings.
- **Native libraries.** Reference one by its logical name (`"name"`, never `"name.dll"`). One gem declares it and ships
  its binary under `runtimes/<rid>/native/`. No csproj names a runtime identifier.
- **Scripts.** A repository script is one PowerShell file ([Scripts](TOOLS.md#scripts)), or a `dotnet` command. No
  `.bat`/`.sh` pairs.
- **Graphics.** Draw through Core's `RenderGraph`. A gem records commands as plain data, and the GPU provider turns
  them into API calls. Only the GPU provider has backend code. Draw into a render target (a `GpuTexture`), and ask
  for its format and size. Never assume a window. Use a GPU feature only if Vulkan 1.3 has it on every GPU that Magic
  runs on, also a Mac's MoltenVK and KosmicKrisp. Anything more is optional, with a path that works without it.
