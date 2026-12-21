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

## Script notes

What the help of a script does not give:

- **Format.ps1.** If something other than the code needs a reference, mark the reference `TreatAsUsed="true"`, and
  the script keeps it. After the script moves static members, make sure that no static initializer reads a static
  that is declared below it.
- **Validate.ps1.** Its steps run in this order: Build, Test, Headless, Screenshot. The Build step fails on a warning
  and on a file that CSharpier would change.
- **AgentTaskComplete.ps1.** The levels, and when to run it, are in
  [Validation](../tools/Agents/skills/PROJECT.md#validation).
- **UpdateReferences.ps1.** It is the one script that runs Cycles. Each view must name an entity with the tag
  `render-reference`, and each entity with the tag must have a view.

### Screenshot.ps1

To stop the camera of a sample and face the spawn direction, send these lines with `-Commands`. The first line sets
the whole component, so it also names the camera's own script:

```powershell
tools/Scripts/Screenshot.ps1 -Commands 'set player.scriptcontainer ''[{"id":100411,"degreesPerSec":0},{"id":100412}]''', 'set player.transform.rotation 0.2164 0 0 0.9763'
```

### VisualTests.ps1

How to read each picture and verdict is in [Reference views](DEBUGGING.md#reference-views).

- Run the visual tests only when the user asks for them.
- The loads of a run go at the same time, as many as `MAGIC_RUN_SLOTS` lets. Such a run has no row of the GPU time
  of a frame. `-Serial` runs one load at a time.
- `JudgeVisualTests.ps1` judges the rows of a run again, with no run of Magic, after a change to a limit.

### FrameBudget.ps1

A window that the system composes stalls the GPU for about 3.5 ms about 15 times a second, in whatever pass runs
then. This sets the 99th percentile. Only full screen on a display that the GPU of the run drives has no such stalls
(`-Display`, `-Mode Fullscreen`). Full screen takes the size of the display. The views draw as many pixels as in the
window, because `Rendering.Resolution` is a size in pixels, but the upscale to a larger display costs more.

## Templates

`tools/VS Templates/` holds the `dotnet new` templates for a gem and a project. Each template is a project in the
solution, so a template that does not compile fails the build. To install the templates, run
`tools/VS Templates/InstallTemplates.ps1`. Run it again after a template changes.

- **A gem:** from the root of the repository, run `Magic new gem Foo -o src/Gems/Foo`.
- **A project:** outside `samples/`, run `Magic new project Foo -o <folder>/Foo`. The new `.magic` file lists no
  gems.
- **A sample:** the samples are one project. To add a sample, add a domain folder to it with a `.domain` file that
  holds `{}`, `import` each file of it in a run of the samples, and `open` it.

### A gem that calls a C library

Add `--native <library>` to make a gem that builds and binds a C library
([Native libraries](GEMS.md#native-libraries)). `dotnet new magic-gem --help` gives each option. For example:

```powershell
Magic new gem Foo -o src/Gems/Foo --native foo --repository https://github.com/example/foo --gitTag v1.0
```

## Analyzers

`tools/Analyzers/` holds a Roslyn analyzer with the rules of the [Code Standards](CODE_STANDARDS.md) that no built-in
rule checks. The id of a rule is `MG` and a number. To add a rule:

1. Write the analyzer, and its code fix in a class next to it. If a fix needs a decision from the author, it does
   the mechanical part and leaves the decision visible.
2. Name the standard that the rule checks in the summary of the analyzer.
3. Add a line to `AnalyzerReleases.Unshipped.md`.
4. Set the severity in `.editorconfig`.
5. Restart Visual Studio. It keeps the analyzer that it loaded first.

## Git hooks

Git runs the hooks in `.githooks/` when `core.hooksPath` names that folder. Do these steps one time for each clone:

1. Run `git config core.hooksPath .githooks`.
2. Install `git-lfs` and run `git lfs install`. Git LFS keeps the reference pictures, and the hooks call it.

The hooks apply the rules of [Commits](../tools/Agents/skills/PROJECT.md#commits),
[Worktrees](../tools/Agents/skills/PROJECT.md#worktrees) and
[Branches and Merges](../tools/Agents/skills/PROJECT.md#branches-and-merges). The comment at the start of each hook
says what the hook checks.

- The checks of a commit and of a push apply only to an agent. The user's own commits and pushes pass.
- `git merge --squash` leaves `SQUASH_MSG` until a commit or a `git reset`. If you drop a squash merge with
  `git restore`, run `git reset` too. If not, the next direct commit on `dev` passes.

Two rulesets on GitHub apply the rules of `dev` and `main` there ([CI](CI.md)), and `.github/rulesets/` holds them.
GitHub does not read these files. Change a ruleset in its file, then send the file with `gh api -X PUT`. The ruleset
of `main` names its required checks by the names of the jobs: if you rename a job, change the ruleset too.
