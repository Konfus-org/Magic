# Tools

The scripts in `tools/Scripts/` build and check Magic. Nothing in `tools/` ships.

`tools/Blender/` holds the Blender add-on that reads a domain of a Magic project into Blender and writes it back
([its README](../tools/Blender/README.md)).

## Scripts

Each script is one PowerShell file. It runs from any folder, and exits `0` when it passes.

The help comment of a script says what the script does and gives each parameter. Read it before the first run of
the script: `Get-Help tools/Scripts/<name>.ps1 -Full`. The section of a script below holds only what its help does
not.

When you write a script, do not use `&&`, `?:` or `??`. Windows PowerShell 5.1 does not have them.

## Traps

Shells:

- If `pwsh` is not installed, run the scripts with `powershell`.
- Do not run `wsl` or a bare `bash` from PowerShell. It starts the WSL virtual machine.
- `powershell -File <script> -Commands 'a', 'b'` joins the list into one string. Use
  `powershell -Command "& <script> -Commands 'a', 'b'"`.
- In Windows PowerShell 5.1, `$PSScriptRoot` is empty in a default value of `param`. Set such a default after the
  `param` block.
- Git Bash changes a switch such as `-bl:/c/...` into a wrong path. Give MSBuild path switches from PowerShell.

Git:

- Run `git commit` and `git merge` in a command of their own. The merge guard reads only one folder from a command:
  that of the first `git -C`, or else of the first `cd` or `Set-Location`
  ([Agent hooks](../tools/Agents/skills/PROJECT.md#agent-hooks)).
- Do not send the output of a merge through `tail`. It hides the failure of the merge.
- Do not run `git add -N .` to get a diff. It stages the deletion of tracked files.
- All the worktrees share one stash list. Do not run a bare `git stash pop`.
- After a build, `git worktree remove` can fail with "Permission denied". It still removes the worktree from git. An
  idle build server holds the empty folder: run `dotnet build-server shutdown`, then delete the folder.
- The root `.gitignore` ignores each folder with the name `Logs`, `Cache` or `Screenshots`, at any depth.

Builds and runs:

- Build a new worktree one time before the first run of `Format.ps1` or `AgentTaskComplete.ps1`. Before the build,
  the generated bindings do not exist, and the format removes the `using` lines for them.
- The scripts that run Magic do not build. They stop when the build of their configuration is older than the C# under
  `src`. After each edit, build in the configuration of the run before the run that checks the edit:
  `tools/Scripts/Validate.ps1 -Only Build -Configuration <configuration>`.
  - `Run.ps1`, `Screenshot.ps1` and `Capture.ps1` run `Debug` when `-Configuration` is not given.
  - `VisualTests.ps1` and `FrameBudget.ps1` run `Optimize` when `-Configuration` is not given.
- Magic compiles the shaders from the source when it runs. Thus a run after a C# edit and no build uses the new
  shaders with the old C#.
- The build does not compile `.slang` files. To check a shader edit, run Magic:
  `tools/Scripts/Validate.ps1 -Only Headless`.
- `Screenshot.ps1` and the Screenshot step of `Validate.ps1` need a display and a GPU.
- A Magic that the user started in a terminal holds `Magic.exe`, and the build then fails at its copy step. Ask the
  user to close it.
- The camera of the samples turns. Two screenshots at different times show different views
  ([Screenshot.ps1](#screenshotps1)).

## Format.ps1

Formats the files that a change touches, and removes each project or package reference that no code uses.
Its passes and options: `Get-Help tools/Scripts/Format.ps1 -Full`.

- If something other than the code needs a reference, mark the reference `TreatAsUsed="true"`. An example is a
  package that only adds build steps. The script keeps it.
- After the script moves static members, make sure that no static initializer reads a static that is declared below
  it. That static is not set yet.

## Validate.ps1

Runs the checks that a change must pass, in this order: Build, Test, Headless, Screenshot. `-Only` runs only the steps
that you name. Each step and option: `Get-Help tools/Scripts/Validate.ps1 -Full`.

The Build step fails on a warning ([Code Standards](CODE_STANDARDS.md)) and on a file that CSharpier would change.

## AgentTaskComplete.ps1

Formats the change, runs the steps of `Validate.ps1` that the level of the change needs, and stamps the state that
passed. The levels, and when to run the script, are in [Validation](../tools/Agents/skills/PROJECT.md#validation). Its
options: `Get-Help tools/Scripts/AgentTaskComplete.ps1 -Full`.

## Run.ps1

Runs Magic on a project for an agent: it names the window with the branch of the worktree, sends the console lines
of `-Commands`, and ends the run at its time limit. An agent starts Magic only with the scripts
([Commands](../tools/Agents/skills/PROJECT.md#commands)). Its options: `Get-Help tools/Scripts/Run.ps1 -Full`.

## Screenshot.ps1

Runs a project with a window until its world loads, takes a screenshot and prints the path of the image. Its
options: `Get-Help tools/Scripts/Screenshot.ps1 -Full`.

To stop the camera of a sample and face the spawn direction, send these lines with `-Commands`. The first line sets
the whole component, so it also names the camera's own script:

```powershell
tools/Scripts/Screenshot.ps1 -Commands 'set player.scriptcontainer ''[{"id":100411,"degreesPerSec":0},{"id":100412}]''', 'set player.transform.rotation 0.2164 0 0 0.9763'
```

## VisualTests.ps1

Runs the visual tests of the reference views against their stored Blender Cycles references, and prints PASS or FAIL
for each view, hour and limit. Its options: `Get-Help tools/Scripts/VisualTests.ps1 -Full`. How to read each
picture and verdict is in [Reference views](DEBUGGING.md#reference-views).

- Run the visual tests only when the user asks for them.
- The defaults are `-Tier Quick`, `-Configuration Optimize` and one run.
- The loads of a run go at the same time: as many as `MAGIC_RUN_SLOTS` lets, and 3 at most. A run of more than one
  load has no row of the GPU time of a frame. `-Serial` runs one load at a time.
- The script stops before it starts Magic when a `.cs` or `.csproj` file under `src` is newer than the last build of
  its project. Then build in the configuration of the run ([Traps](#traps)).

## JudgeVisualTests.ps1

Judges the rows of a run of `VisualTests.ps1` again, with no run of Magic, after a change to a limit or a tolerance.
Its options: `Get-Help tools/Scripts/JudgeVisualTests.ps1 -Full`.

## UpdateReferences.ps1

Renders the Blender Cycles reference of each view and hour and stores it in the repository. It is the one script
that runs Cycles. Its options, and when a reference is stale: `Get-Help tools/Scripts/UpdateReferences.ps1 -Full`.

Each view must name an entity that has the tag `render-reference` in the domain of the view, and each entity with
the tag must have a view. If not, the script stops before it renders and names the entity.

## Capture.ps1 and ReadCapture.ps1

`Capture.ps1` captures one settled frame of a reference view with RenderDoc. `ReadCapture.ps1` prints what a capture
holds. Their options: `Get-Help tools/Scripts/Capture.ps1 -Full` and `Get-Help tools/Scripts/ReadCapture.ps1 -Full`.
The recipe for each fault is in [RenderDoc capture](DEBUGGING.md#renderdoc-capture).

## Profiling.ps1

Takes, waits for or releases a profiling turn, and gives a run slot to a script that runs Magic or the tests (the
[profiling skill](../tools/Agents/skills/profiling/SKILL.md), [Commands](../tools/Agents/skills/PROJECT.md#commands)).
Its options: `Get-Help tools/Scripts/Profiling.ps1 -Full`.

## FrameBudget.ps1

Measures the frame time of the cabin sample at held views against the frame budget of its `-Configuration`. Its
options: `Get-Help tools/Scripts/FrameBudget.ps1 -Full`.

The script does not read the `domain` field of a view: its views are in the domain that the project opens first.

The run opens a 1920x1080 window on display 1, as `Run.ps1` does. A window that the system composes stalls the GPU
for about 3.5 ms about 15 times a second, in whatever pass runs then. This sets the 99th percentile. Only full screen
on a display that the GPU of the run drives has no such stalls (`-Display`, `-Mode Fullscreen`). Full screen takes
the size of the display: set `TemporalAntiAliasing.Upscaling` to keep the pixels that the views draw near those of
the window. On the RTX 3070 Ti laptop, display 0 is the monitor that the NVIDIA GPU drives, and the AMD GPU drives the
laptop panel.

## Templates

`tools/VS Templates/` holds the `dotnet new` templates for a gem and a project. Each template is a project in
the solution, so a template that does not compile fails the build. To install the templates, run
`tools/VS Templates/InstallTemplates.ps1`. Run it again after a template changes.

### Make a gem

From the root of the repository, run `Magic new gem Foo -o src/Gems/Foo`. The template also adds the project to the
`Gems` folder of the solution.

#### A gem that calls a C library

Add `--native <library>` to make a gem that builds and binds a C library
([Native libraries](GEMS.md#native-libraries)). `dotnet new magic-gem --help` gives each option and its default. For
example:

```powershell
Magic new gem Foo -o src/Gems/Foo --native foo --repository https://github.com/example/foo --gitTag v1.0
```

For other metadata of the `NativeLibrary` item, such as `Url`, `Unbound` or `Language`, edit the csproj.

### Make a project

1. Outside `samples/`, run `Magic new project Foo -o <folder>/Foo`.

The new `Foo.magic` lists no gems. `Project` in `src/Core/Projects/Project.cs` has each key that the file can hold.

The samples are one project, `samples/Samples.magic`. To add a sample, add a domain to it:

1. Make the folder `samples/Domains/Foo/`, with `Foo.domain` that holds `{}` and a `globals.global` with the domain's
   entities.
2. Open the samples, and type `import samples/Domains/Foo/Foo.domain` and `import samples/Domains/Foo/globals.global`.
   Each file gets its `.meta` with a new id.
3. Type `open Foo`.

## Analyzers

`tools/Analyzers/` holds a Roslyn analyzer with the rules of the [Code Standards](CODE_STANDARDS.md) that no built-in
rule checks. Each other project in the solution runs it.

The id of a rule is `MG` and a number. To add a rule:

1. Write the analyzer, and its code fix in a class next to it. The class has the name of the rule, with `CodeFix` in
   place of `Analyzer`. If a fix needs a decision from the author, it does the mechanical part and leaves the
   decision visible.
2. Name the standard that the rule checks in the summary of the analyzer.
3. Add a line to `AnalyzerReleases.Unshipped.md`.
4. Set the severity in `.editorconfig`.
5. Restart Visual Studio. It keeps the analyzer that it loaded first.

## Git hooks

Git runs the hooks in `.githooks/` when `core.hooksPath` names that folder. Do these steps one time for each clone:

1. Run `git config core.hooksPath .githooks`.
2. Install `git-lfs` and run `git lfs install`. Git LFS keeps the reference pictures, and the hooks call it.

The hooks apply the rules of [Commits](../tools/Agents/skills/PROJECT.md#commits),
[Worktrees](../tools/Agents/skills/PROJECT.md#worktrees) and [Branches and
Merges](../tools/Agents/skills/PROJECT.md#branches-and-merges). The comment at the start of each hook says what the hook
checks.

- The checks of `commit-msg` and `pre-push` apply only to an agent, which Claude Code marks with `CLAUDECODE`. The
  user's own commits and pushes pass.
- `pre-push` refuses each push from an agent. The user pushes.
- `prepare-commit-msg` starts the subject of a commit with `type: `. The type is `docs` when each staged file is
  Markdown. If not, it is the type of the branch. Only when the branch gives no type, the staged files give it:
  `ci`, `build` or `test` when each of them is a file of that kind.
- `post-commit`, after a commit on `dev` in the main checkout, deletes each branch that no worktree holds and whose
  work is in `dev`, also after a squash merge. It lists each other branch that no worktree holds. It never changes or
  removes a worktree, so a branch that a session's worktree holds stays until Claude Code removes that worktree.
- `git merge --squash` leaves `SQUASH_MSG` until a commit or a `git reset`. If you drop a squash merge with
  `git restore`, run `git reset` too. If not, the next direct commit on `dev` passes.

Two rulesets on GitHub apply the rules of `dev` and `main` there ([CI](CI.md)). `.github/rulesets/main.json` and
`.github/rulesets/dev.json` hold them.

- The ruleset of `main` names its required checks by the names of the jobs. If you rename a job or change the
  systems of the build, change the ruleset too.
- GitHub does not read these files. Change a ruleset in its file, then send the file. The first command lists the
  rulesets with their numbers:

  ```sh
  gh api repos/Konfus-org/Magic/rulesets
  gh api -X PUT repos/Konfus-org/Magic/rulesets/<number> --input .github/rulesets/main.json
  ```
