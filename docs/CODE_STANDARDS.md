# Code Standards

These rules are for each `.cs` file and build file in Magic. [Shader Standards](SHADER_STANDARDS.md) has the rules for
Slang. New code follows these rules. Old code changes to follow them when you change it.

A tool holds each rule that a tool can check: CSharpier the layout, `.editorconfig` and the
[analyzers](TOOLS.md#analyzers) the style, and the `BannedSymbols` files the banned calls. Each warning fails the
build. This page has the rules that no tool can check.

## How we write code

Write the engine as data that flows through functions. `App` is the example: read it before you write code.

- **Top to bottom.** A reader starts at `Program.Main` and follows direct calls down, with go-to-definition alone. Do
  not chain events into more events.
- **Each line has a purpose.** Do not write a line that the reader can lose. If a line can be simpler, make it simpler.
- **An obvious order.** Put things in the order that they occur. Put like things together, and the important thing
  first.
- **Setup is in the constructor.** After the constructor, the object is whole. Do not make a caller remember a second
  call.
- **One job, one name, one home.** When two places do the same thing, one function does it. One word means one thing
  in all the code.
- **Nothing is global.** No static state that changes. `App` makes what the process holds, and passes it down.
- **Data is plain.** A record or a context holds things, not behaviour. No object that only guards its own fields, and
  no type that only forwards calls.
- **Shallow.** Flat methods, flat folders, short call chains, and inheritance of one level at most.
- **Nothing for a case that no one has.** Add an edge case, an option or an interface when a user needs it.
- **Delete dead code.** Do not keep it in a comment. No unused member, parameter or overload.

[Simplest First](../tools/Agents/skills/cleanup/SKILL.md#simplest-first) has the rules that keep a change small.

## Ground rules

- These rules come first, then the Framework Design Guidelines of .NET. Use current C# and .NET.
- No reflection in Core, the gems, the code of a project and the tests. The one exception is the development loader
  of Core, which loads the code of the gems.
- A value that the build knows, such as a folder or a version tag, is a constant in `BuildInfo`.
- Use a known pattern only for the problem that it solves, and name it in a comment.
- Code or a value from a published work names its source (the cite-sources skill).
- Managed dependencies come from NuGet. A package with a high or critical vulnerability fails the restore.
- Build a native library from source, or download it as its author publishes it. No third-party wrapper or binary.
- No keys, tokens or passwords in code, configuration or workflows.

## Visibility

- Public is for what a gem or a game script uses. Each other thing is `internal` or private.
- Keep the internal members of a type few. Each one is a place that other code can attach to.
- A type that only one gem uses stays in that gem, internal. Core holds the types that gems share.
- Add an interface only to swap a gem or to reach outside the process, such as the disk, the GPU or the window.

## Gems

[Gems](GEMS.md) says what a gem is and how its parts work together. These are the rules for its code:

- `Register(GemDescription gem)` says in plain code what the gem adds. It holds no state, and nothing is found by
  reflection.
- A part is an `internal` class with one job. It holds the state of the gem for one run, and its constructor takes
  each thing that it depends on.
- Name a part for its interface, such as `Renderer`, `Window` or `Importer`.
- A service starts in its constructor and ends in `Dispose`. Do not write paired start and stop calls.
- Where Core needs something from a gem, a part implements an interface of Core. Add the interface when a gem first
  needs it.
- Gems talk through message structs (`IEvent`), and pass what they draw as the data of the render steps. A gem never
  takes another gem's part to draw.
- Work that a hook starts on a worker arrives in a later frame, as a message.
- A change of the world is a call on `World`. Work over many entities is a function over chunks.
- A value that a player, a game or a developer tunes is a member of the settings of its gem. It is never a const, a
  `#if DEBUG` choice or a CLI string.
- The category of a setting is its subject, not its gem, such as `Rendering.Shadows`. A setting that turns a feature
  on is `Enabled`, and each other boolean is `Is<Adjective>`.
- A component is an unmanaged struct with public fields that implements `IComponent`.
- A game is its assets and scripts, never a gem.

## Async

- Work that can take longer than a frame has this shape, with no defaults. Drop `progress` or `cancel` when it has no
  use.

  ```csharp
  Task<Result<T>> NameAsync(/* inputs */, IProgress<LoadProgress>? progress, CancellationToken cancel);
  ```

- A method that returns a task ends in `Async`, and no other method does. A test is the exception.
- Each `await` has `.ConfigureAwait(false)`. The exceptions are `await threads.Enter(...)` and the awaits in tests.
- Await each task, keep it, or call `.FireAndForget(log)`. No `_ =` and no `async void`.
- Cancellation ends the task with `OperationCanceledException`, never a failed `Result`.
- Nothing blocks the game thread or the render thread. A wait that is permitted has a comment that says why.
- A worker gives an engine thread data: a message, a `Channel<T>` or a value written whole. No lock on a collection
  that two threads share.
- Background work is a task. A part owns a thread only when a native library ties its state to one thread.
- A timeout is the caller's, through a linked token source.

## Failures and null

- Return a `Result` for what content or the machine can break: I/O, import, compile, readback.
- Throw only for a mistake of a programmer or a gem that cannot exist. Use the throw helpers, and never `Exception`
  itself.
- Never catch and drop. Log what you catch, or `throw;`. Catch `Exception` only where one failure must not stop the
  run.
- Broken content logs an error and shows a visible stand-in. It never stops the frame.
- A log line says what occurred and to what, one time. A line that repeats each frame is `log.Verbose` or a metric.
- A class that logs takes the `Log` in its constructor. A static function takes it as its last parameter. No static
  gives it.
- `Assert` is for a state that cannot occur. It ends the process with a crash file.
- No null-forgiving `!`. Do not make a value nullable when it is always there.
- Handle a missing value where you read it, with a guard clause, `is not { } value` or `??`.

## Performance

- Outside the frame loop, write the simple version first. Optimize only after you measure, in an `Optimize` build.
- Code that runs each frame uses no LINQ, no closure and no string format. Use plain loops and delegates made one
  time.
- Pass `Span<T>` and `ReadOnlySpan<T>`, not slices of an array.
- Return `ValueTask` from a method that usually finishes synchronously.
- Call a frequent native function through a function pointer (`delegate*`).

## Cross platform

All code runs on Windows, Linux and macOS.

- **Paths.** Build a path with `IFileSystem.Combine` and split it with `IFileSystem.GetParent`. Do not write a
  separator, a drive letter or an absolute path. An asset path uses `/`, and only `Assets` makes it an OS path.
- **Case.** A file name in code, in an asset or in a build file matches the disk exactly.
- **Disk.** All disk access goes through `IFileSystem`. Output goes next to Magic in a folder for each kind. Only the
  cache, the error reports, and the settings and saves of a project go in the local application data of the user.
- **Text.** Write files with `\n`, as UTF-8 without a BOM. Accept `\r\n` and a BOM when you read. Parse and format
  numbers and dates culture-invariantly.
- **Platform code.** No OS API in Core. Platform code is in a gem behind an interface of Core.
- **Native libraries.** Name one by its logical name, never `"name.dll"`. One gem declares it and ships its binary.
- **Scripts.** A script of the repository is one PowerShell file ([Scripts](TOOLS.md#scripts)) or a `dotnet` command.
- **Graphics.** Draw through the `RenderGraph` of Core, into a render target. Only the GPU provider has backend code.
  Use a GPU feature only if Vulkan 1.3 has it on each GPU that Magic runs on.

## Names

- A name reads well as `Class.Member(arguments)`: `App.Exit()`, `Frame.Next(...)`. Put the action first and the
  subject second.
- If a name needs its summary to make sense, such as `Process()`, give it a better name.
- Each verb means one thing:

  | Verb | Meaning |
  | --- | --- |
  | `Get` | Never fails, but can return null when there is nothing. |
  | `Find` | Searches, and can find nothing. |
  | `Try` | Returns whether it worked, with the result in an `out` or a `Result`. |
  | `Create` | Makes something new. Never `Make`. |
  | `To`, `Parse`, `Format` | Convert, read text, write text. |
  | `Register` | Gives something to a service, and returns the `Subscription` that takes it back. |
  | `Add`, `Remove` | Belong to collections. |
  | `Is`, `Has`, `Can` | Return a bool. |

- A method that returns a value is never a bare noun.
- A number that is a time ends in its unit, such as `FixedStepSec`. A `TimeSpan` does not.
- No name of one letter, except a loop counter, `x`, `y`, `z` and the coefficient of a formula.
- Do not use `Manager`, `Helper`, `Handler`, `Util`, `Info` or `Impl` in a name.

## Layout

### Folders and files

- A namespace is the root namespace of the project and its folders.
- Core is one project, the API that the gems compile against. A new area is a new folder, never a new project.
- The host is `Program.cs` alone. It makes the `App` and runs it.
- A file has the name of its main type. Small types that belong with it can share the file.
- A folder exists only when it holds something. Do not give a subfolder the name of a type in it.
- `Resources/` is reserved: the engine loads the assets of a gem, and of Core, from that folder.
- A csproj of a gem states its `Description`, `Version` and `Authors`, and nothing else.

### The order in a type

Order the members for the reader, not in the order that you wrote them. `App` is the example.

- **Group by what the members do.** Members that do one job are together, such as the loops of the three threads, or
  the members of the exit.
- **Order the groups by importance.** The group that the type is for comes first. The helpers of an edge case come
  last.
- **Order a group as a run reaches it.** The entry point is first, then what it calls, down to the small ones. A
  reader never scrolls up to find the next call.
- **A member is next to its only caller.** If the analyzer puts a step far from the one method that uses it, make the
  step a local function of that method.
- **Fields and constructor lines follow the same order,** so that a field, its setup and its use are in the same
  place in each list.

The analyzer MG0001 sets the order of the kinds: fields first, then constructors, properties and methods, with public
before private. `Format.ps1` applies it. The rules above are for the order in one kind.

### Classes

- A class is `sealed` by default. It is `abstract` or `static` when that is its job.
- A class that owns something to dispose derives from `Disposable`, and calls `Track` on each thing in the order that
  it makes them. Override `OnDispose()` only for cleanup that `Track` cannot express.
- An extension member is for a type that the project does not own, or for an interface.

### Methods

- A method reads from top to bottom: guard clauses, setup, the main path, the result, then local functions.
- Do not nest three levels deep. Use a guard clause, an early `continue`, or a method with the name of the step.
- A method can be long when it is one flow. A step becomes a method when a second caller needs it, or when its name
  tells the reader what a long step does.
- A method takes its parts as parameters when that shows what it uses. A method that takes ten things takes one owner
  of them.
- Do not add a `bool` parameter that makes a method do a different job. Write two methods.
- Use a call chain where it says the thing in one sentence. No method that only calls the function that it gets, such
  as `Pipe` or `Then`.
- A description is plain data in an object initializer, with `required` for what the caller must give. Use a builder
  only where an initializer cannot express a value that is valid only when complete.

### Assets

- An asset type holds what its users read: plain data, no JSON attributes, no I/O. An importer reads its file format,
  and an exporter writes it. That is their one job.
- An asset type that gems share is Core's. One that only a gem reads is that gem's.
- The import settings of an asset type are one `sealed record`. Each default is the initializer of its property and
  is nowhere else.
- Read and write all JSON with the `JsonFormat` that the caller or the services give.
- Refer to an asset by its typed handle, never a path, except in code that starts from a name.
- A "nothing" value is a static `None` on its type.

## Comments

- The [ste-docs skill](../tools/Agents/skills/ste-docs/SKILL.md#code-comments) says when to write a comment.
- A `<summary>` is one sentence that says what the member is for. Only public API has one.
- A `//` comment says why, and covers the block down to the next blank line. A line that needs a comment to say what
  it does gets a better name.
- Code that has its shape for a tool says so in a comment that names the tool.
- No divider comments and no `#region`.
