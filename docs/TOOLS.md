# Tools

The scripts in `tools/Scripts/` build and check Magic. Nothing in `tools/` ships.

`tools/Blender/` holds a Blender add-on that reads a domain of a Magic project into Blender and writes it back:
File > Import > Magic (.magic) and File > Export > Magic (.magic). Object Properties > Magic holds the components of
an entity. The reference tools build their Cycles scene with its import
([Reference views](DEBUGGING.md#reference-views)). The add-on runs the Magic program that a person sets in its
preferences and builds nothing. How to install it, how to set that program, and what the export writes and skips,
are in [its README](../tools/Blender/README.md).

## Scripts

Each script is one PowerShell file. It runs from any folder, and exits `0` when it passes.

The help comment of a script lists its parameters: `Get-Help ./tools/Scripts/Validate.ps1 -Full`.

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

- Run `git commit` and `git merge` in a command of their own. The agent hooks read the folder of the first `git -C`
  or `cd` in the command, and not that of a `Set-Location`. Do not send the output of a merge through `tail`, which
  hides its failure.
- Do not run `git add -N .` to get a diff. It stages the deletion of tracked files.
- All the worktrees share one stash list. Do not run a bare `git stash pop`.
- After a build, `git worktree remove` can fail with "Permission denied". It still removes the worktree from git. An
  idle build server holds the empty folder: run `dotnet build-server shutdown`, then delete the folder.
- The root `.gitignore` ignores each folder with the name `Logs`, `Cache` or `Screenshots`, at any depth.

Builds and runs:

- Build a new worktree one time before the first run of `Format.ps1` or `AgentTaskComplete.ps1`. Before the build,
  the generated bindings do not exist, and the format removes the `using` lines for them.
- `Run.ps1`, `Screenshot.ps1`, `VisualTests.ps1` and `FrameBudget.ps1` do not build. Build after each edit, before
  the run that checks it, in the configuration that the run uses: its `-Configuration`, `Debug` when not given
  (`Optimize` for `FrameBudget.ps1`). For a run with `-Configuration Optimize`, build with
  `Validate.ps1 -Only Build -Configuration Optimize`. Else `FrameBudget.ps1` measures the last Optimize build. Magic compiles the shaders
  from the source when it runs, so a run after a C# edit and no build pairs the new shaders with the old C#.
- The build does not compile `.slang` files. Run Magic to check a shader edit: `Validate.ps1 -Only Headless`.
- A Magic that the user started in a terminal holds `Magic.exe`, and the build then fails at its copy step. Ask the
  user to close it.
- The camera of the samples turns. Two screenshots at different times show different views.

## Format.ps1

Formats the `.cs`, `.csproj`, `.props` and `.targets` files that are different from the last commit, and new files.
`-All` formats all the files.

The script puts the members of each type in order, applies the code style and lays out the code with CSharpier. Then
it builds the solution and removes each project or package reference that no code uses.

- The script does not apply a fix that deletes, adds or renames code. The build still reports it.
- If something other than the code needs a reference, mark the reference `TreatAsUsed="true"`. An example is a package
  that only adds build steps. The script keeps it.
- If a project does not build, the script does not check the projects that depend on it. The next run removes the
  references that they do not use.
- After the script moves static members, make sure that no static initializer reads a static that is declared below
  it. That static is not set yet.

## Validate.ps1

Runs the checks that a change must pass. It runs these steps in order, and stops at the first that fails:

1. **Build:** builds `src/Magic.slnx`. Each warning is an error. A file that CSharpier would change is an error too.
2. **Test:** runs the tests against that build ([Tests](#tests)).
3. **Headless:** runs all the sample projects at the same time, without a window, under `--fail-on-error`. Each run
   types `exit` when its world loads. The step passes when each run exits `0`. A run that is not done after `-Seconds`
   fails. A run that fails prints its last output.
4. **Screenshot:** runs `Screenshot.ps1` on each sample project. This step needs a display and a GPU.

`-Only` runs only the steps that you name. `-Project` runs other projects.

## AgentTaskComplete.ps1

Picks the level from the diff, runs `Format.ps1`, then the steps of `Validate.ps1` that the level needs. If the steps
pass, it stamps the exact files of the checkout with the level. `-Change` names the level by hand. The levels, when to
run the script and what a stamped state skips are in [Validation](skills/PROJECT.md#validation). The script adds these:

- If the change touches only files in sample folders, Markdown aside, only those samples run.
- At the `Docs` level, a `.cs` or `.slang` file passes when each changed line is a `//` comment. The script refuses a
  change that has a file outside the level.
- A stamp at a higher level counts as a stamp at the level.
- At the `Visual` level, it ends with the instruction to run the visual tests.
- The run of only the build is for a pull that git merged with no conflict, of a stamped state into a stamped state.

## Run.ps1

Runs a project for an agent, and names the window with the branch of the worktree. The window has that name from the
moment it opens, because the script gives the name to Magic with `--name`. End `-Commands` with `exit` to end the run.
`-Configure` gives settings to the run, as `Category.Member=value`.

The window opens on the display after the main one, behind the window that has the focus, so that it does not interrupt
the user. Use `-Display` to select a different display. `Screenshot.ps1` does the same with the name and the display.

The project's name shows in the title bar when the run gives no `--name`.

## Screenshot.ps1

Runs a project with a window until its world loads. Then it takes a screenshot and prints the path of the image.
The output holds only the paths of the screenshots. What a line of `-Commands` gives back that is not a screenshot,
such as the JSON of a `query`, shows after the log.

The screenshot shows the scene only. To photograph a failure:

- `-AllowErrors` lets a run that logs errors go on and take its screenshots. The script prints the `[Error]` lines of
  the run before the paths.
- `-Window` also captures the client area of the window to a PNG next to each screenshot, with `-window` in its name.
  The capture shows what is drawn onto the window too, such as the banner of a failure and the debug UI. It copies
  the screen, so keep other windows off the window of Magic. It needs Windows.

The camera of the sample turns. To stop it and face the spawn direction, send these lines with `-Commands`. The
whole component is written, so the line names the camera's own script beside the one that turns it. A value in JSON
goes in single quotes, which is what keeps its double quotes, and each of those single quotes is doubled inside the
single-quoted line of PowerShell:

```powershell
tools/Scripts/Screenshot.ps1 -AllowErrors -Window -Commands 'set player.scriptcontainer ''[{"id":100411,"degreesPerSec":0},{"id":100412}]''', 'set player.transform.rotation 0.2164 0 0 0.9763'
```

## VisualTests.ps1

Runs the visual tests of the views against their Blender Cycles references and prints PASS or FAIL for each view,
hour and limit, with the paths of the AgX side-by-side pictures and of the report page.

```pwsh
tools/Scripts/VisualTests.ps1                                      # every view at each of its hours
tools/Scripts/VisualTests.ps1 -View cabin-wall,cabin-outside -Hour 12,22
tools/Scripts/VisualTests.ps1 -View cabin-outside -Hour 12 -Tier Quick
tools/Scripts/VisualTests.ps1 -View cabin-room -Hour 12 -Configure ShadowMaps.MaxSpotLightShadowMaps=0  # an A/B of a setting
```

`-Tier Quick` takes the still frames and the two camera angles beside the view. `-Tier Full`, the default, takes the
turns, the strafe and the light change as well, and so it judges the settle rows and the noise of a move too.

It stops before it starts Magic when a `.cs` or `.csproj` file under `src` is newer than its project's last build:
run `tools/Scripts/Validate.ps1 -Only Build` first ([Traps](#traps)).

The run waits for the picture to settle in frames, then in seconds (`waitFrames` and `waitSeconds` in
`VisualTests.json`: 120 frames and 5 s for the settle). The frames make sure that a GPU that other runs share draws
enough of them. The seconds let what settles over time, as the eye's adaptation does, settle the same at any frame
rate. The time limit of the run is `-Seconds`.

`-Against <the folder of a run>` prints BETTER, SAME or WORSE beside each row against that control run. Each run keeps
its own folder, which it prints. `-Validate` runs Magic with sync validation on. A run stops at the first error in
Magic's log, a validation error too, and names it. `-Repeat <n>` runs each view and hour n times and prints the spread
of each row. What a verdict beside PASS or FAIL means, and what the command's exit code says, are in
[Reference views](DEBUGGING.md#reference-views).

The views, their hours and the world points it measures are in `tools/Scripts/ReferenceViews.json`, and the limits
are in `tools/Scripts/VisualTests.json`. It needs Blender. Give its path with `-Blender` when it is not the default
one. What it runs, and how to read each picture and each verdict that it writes, is in
[Reference views](DEBUGGING.md#reference-views).

A view is in one domain of its project:

- A view with no `domain` field is in the domain that the project opens first.
- A view with a `domain` field is in the domain of that name, as `"domain": "Volumes"`. The name is the one that the
  console command `open <name>` takes.

Each script that takes a view reads the field: `VisualTests.ps1`, `UpdateReferences.ps1` and `Capture.ps1`. The run
opens the domain of a view before it puts the camera at the view. `FrameBudget.ps1` does not read the field: its
views are in the domain that the project opens first.

`propsDomain` of `scene` in `VisualTests.json` names the domain that holds the fire and the lantern. The run holds
them still only for a view of that domain.

## JudgeVisualTests.ps1

Judges the rows of a run of `VisualTests.ps1` against the limits, prints a table of each view and hour, and writes
the report page: one HTML file with each table and the pictures of each measure, the failing and the worse rows
first. The page asks nothing of the network and runs no script, so it opens from the file alone. `VisualTests.ps1`
calls it at the end of a run, and writes `rows.json` beside the folders of the run for it. Run it by hand on the
same folder after a change to a limit or a tolerance, and the run is judged again with no run of Magic:

```pwsh
tools/Scripts/JudgeVisualTests.ps1 -Run <the folder of a run>
```

It needs no Blender and no Magic.

## UpdateReferences.ps1

Renders the Blender Cycles reference of each view and hour of `ReferenceViews.json` and stores it in the repository.
This is the one script that runs Cycles. Run it by hand after a change to the scene: the materials, the models, the
lights, the camera of a view, the hours, or the code that builds the scene in Blender.

```pwsh
tools/Scripts/UpdateReferences.ps1                                   # what is missing or stale
tools/Scripts/UpdateReferences.ps1 -View cabin-room -Hour 12 -Samples 64
tools/Scripts/UpdateReferences.ps1 -All                              # every view and hour again
tools/Scripts/UpdateReferences.ps1 -View cabin-room -Hour 12 -Passes # with Cycles' passes, for the term rows
tools/Scripts/UpdateReferences.ps1 -Masks                            # the masks of the sky and the glass, no render
tools/Scripts/UpdateReferences.ps1 -Restamp                          # the hashes of the scene as it is, no render
```

A reference is stale only when something that can reach its view changed. The manifest keeps two hashes of each
reference:

| Hash | What it holds | When it tells the reference current |
| --- | --- | --- |
| `files` | The render and every file of the scene. | Nothing in the scene's files changed. No run of Magic. |
| `scene` | What reaches the view (below), from one headless run of Magic with `query domain --digest` for each domain. | Nothing that reaches the view changed. |

The `scene` hash of a view holds these, from the domain of the view ([VisualTests.ps1](#visualtestsps1)):

- The render: the view's entry, the hour, the samples, the size, Cycles' settings and `PICTURE_VERSION`.
- The camera: the transform of the view's entity.
- Each entity that lights or fills the whole scene, as the sky and the sun: any entity with no `Renderer`, no
  `PointLight` and no `RectLight` that is more than a transform and tags.
- Each entity with a `Renderer` whose model's box comes within the view's reach, and each `PointLight` and
  `RectLight` within the reach. The reach is 1000 m around the camera, or the view's `reach` field in
  `ReferenceViews.json`. It is wide, because a bounce of light, a shadow and a reflection reach past the frustum.
- With each such entity, its name, its components but its tags, and the bytes of each file that it names, with the
  `.meta` of the file: its model, its materials and their textures.
- Each file of the scene that no entity names and that is no prefab, for each view. So a file that the hash does not
  know of makes every reference stale.

Thus a tag such as `static`, or an entity that moves far from a view, does not make that view stale. When a reference
is current by its `scene` hash, the script writes the `files` hash of the scene as it is now, so that the next run needs
no run of Magic. `-Restamp` writes both hashes of the scene as it is, with no render: use it only for references that
are of that scene, such as after a change to how the hashes are made.

The cabin views' references (all but `cabin-ceiling`, the cave views and `leak-room`) were rendered before the Cave
moved out of the cabin's bounds, and were restamped on a measurement. With the Cave moved, the mean of a frame changes
by at most 0.08%, and the mean of one sixteenth of a frame by at most 2%. Render them again when that error matters.

One build of the scene in Blender holds one domain. The script renders the views of each domain in a run of Blender
of its own.

Before it renders, the script asks Magic for the entities with the tag `render-reference` in each domain that a view
names. It stops with a message that names the entity in these cases:

- A view names an entity that does not have the tag in the view's domain.
- An entity of such a domain has the tag, and no view of that domain names it.

`tools/Reference/References` holds one reference of each view and hour, and git keeps them with Git LFS. A new clone
needs `git lfs install` one time, and the checkout step of a CI job needs `lfs: true`. What each stored file holds is
in [Reference views](DEBUGGING.md#reference-views).

It needs Blender. Give its path with `-Blender` when it is not the default one. It builds Magic one time and gives
Blender the program of that build, which Blender starts with no window.

## Capture.ps1 and ReadCapture.ps1

`Capture.ps1 -View <view> -Hour <hour>` captures one settled frame of a reference view with RenderDoc and prints the
path of the capture. It opens the view's domain first ([VisualTests.ps1](#visualtestsps1)).
`ReadCapture.ps1 -Capture <file.rdc> -Ask actions|textures|pixel|event` prints what the capture
holds, through RenderDoc's own `qrenderdoc.exe`. Both need RenderDoc, which the user installs. What each one tells,
and the recipe for each fault, are in [RenderDoc capture](DEBUGGING.md#renderdoc-capture).

## Profiling.ps1

Takes, waits for or releases a profiling turn (the [profiling skill](skills/profiling/SKILL.md)). What waits during
a turn of another worktree, and the run slots, are in [Commands](skills/PROJECT.md#commands). On a system other than
Windows, `Format.ps1` and the build of `Validate.ps1` wait too.

`-Slot` waits for a free run slot, and gives the slot to the script that asked for it. `Run.ps1`, `Screenshot.ps1`
and the test and headless steps of `Validate.ps1` hold a slot while they run. A slot is a file in the git folder that
its holder keeps open. The system frees the slot when the holder stops, and thus a run that is killed does not keep
its slot. The wait for a slot ends after the time in the script, with a message that names the holder.

## FrameBudget.ps1

Measures the frame time of the cabin sample against the frame budget. One run of Magic at 1920x1080 holds the camera
and the hour, goes to each view of `-Views`, and measures it with `query stats all`. For each view the script prints
the mean, the 99th percentile and the worst frame, the GPU time of a frame, and the passes that take the most GPU time.
It exits `1` when the 99th percentile frame of a view is over the budget of its `-Configuration`.

Take a profiling turn first, so that no other run shares the GPU. `-Configure` gives settings to the run, to measure
with one stage off.

## Templates

`tools/VS Templates/` holds the `dotnet new` templates for a gem and a sample project. Each template is a project in
the solution, so a template that does not compile fails the build.

To install the templates, run `tools/VS Templates/InstallTemplates.ps1`. Run it again after a template changes.

### Make a gem

From the root of the repository, run `Magic new gem Foo -o src/Gems/Foo`. Or, in Visual Studio:

1. Right-click the solution.
2. Select Add > New Project > Magic Gem.
3. Give the gem a name.
4. Set its location to `src/Gems`.

The template makes `src/Gems/Foo/Foo.csproj` and `EntryPoint.cs`. It also makes the settings of the gem,
`FooSettings.cs`, and a part that logs that the gem runs. It adds the project to the `Gems` folder of the solution. The
csproj of the gem states its `Description`, `Version` and `Authors`.

#### A gem that calls a C library

Add `--native <library>` to make a gem that builds and binds a C library ([Native libraries](GEMS.md#native-libraries)).
The template then writes the `NativeLibrary` item in the csproj and allows unsafe code. Other options give the
repository, the tag, the headers and the CMake arguments of the library. `dotnet new magic-gem --help` gives each
option and its default. For example:

```powershell
Magic new gem Foo -o src/Gems/Foo --native foo --repository https://github.com/example/foo --gitTag v1.0
```

For other metadata of the item, such as `Url`, `Unbound` or `Language`, edit the csproj.

`Magic new <template> <name>` runs `dotnet new magic-<template>`. It passes on each option that Magic does not know,
such as `-o`.

### Make a sample project

1. From the root of the repository, run `Magic new project Foo -o samples/Foo`.
2. Run `dotnet sln src/Magic.slnx add samples/Foo/Samples.Foo.csproj --solution-folder Samples/Foo`.
3. In `src/Magic.slnx`, add `<File Path="../samples/Foo/Foo.magic" />` to the `/Samples/Foo/` folder.

Or, in Visual Studio:

1. Right-click the `Samples` solution folder and select Add > New Solution Folder. Give it the name of the sample.
2. Right-click the new folder and select Add > New Project > Magic Project.
3. Set its location to the `samples` folder of the repository.
4. Right-click the new folder and select Add > Existing Item. Select the `.magic` file of the sample.

The template makes `samples/Foo/Foo.magic`, which lists no gems, and `Samples.Foo.csproj`. When you run the csproj, it
builds Magic and opens the project ([Samples](../README.md#samples)).

The `.magic` file can also name these assets, each as `{ "id": <asset id> }`:

- `entryPoint`: the domain that the run opens first. If it is not set, the run opens the default domain.
- `loadingScreen`: the domain that shows while a domain replaces the world. If it is not set, the engine's loading
  screen shows.
- `player`: the prefab that the run puts at the spawn of a domain. If it is not set, the run puts nothing there.

## Analyzers

`tools/Analyzers/` holds a Roslyn analyzer with the rules of the [Code Standards](CODE_STANDARDS.md) that no built-in
rule checks. Each other project in the solution runs it, through `Directory.Build.props`.

- The id of a rule is `MG` and a number. The summary of the rule class tells what it checks and names the standard.
- The build and the editor report the rules as they report other rules. `.editorconfig` sets their severities.
- Each rule has a code fix in a class next to it. The class has the name of the rule, with `CodeFix` in place of
  `Analyzer`. The editor offers the fix, and `Format.ps1` can apply it.
- If a fix needs a decision from the author, the fix does the mechanical part and leaves the decision visible.

To add a rule:

1. Write the analyzer and its code fix.
2. Name the standard that the rule checks in the summary of the analyzer.
3. Add a line to `AnalyzerReleases.Unshipped.md`.
4. Set the severity in `.editorconfig`.
5. Restart Visual Studio. It keeps the analyzer that it loaded first.

## Git hooks

Git runs the hooks in `.githooks/` when `core.hooksPath` names that folder. Run `git config core.hooksPath .githooks`
once for each clone. `AgentTaskComplete.ps1` and the start of a Claude Code session also set it
([Commits](skills/PROJECT.md#commits)). The file `.githooks/types` holds the types of a commit and of a branch, and
`commit-msg` and `prepare-commit-msg` read it.

The checks of `commit-msg` and `pre-push` apply only to an agent, which Claude Code marks with `CLAUDECODE`. The user's
own commits and pushes pass.

- `prepare-commit-msg` starts the subject of a commit with `type: `, such as `feat: `. The type comes from the name of
  the branch. If all the staged files are Markdown, CI, build or test files, the type comes from them.
- `commit-msg` refuses a commit if its subject does not start with `type: `, or if it has a scope such as
  `feat(core): `.
- `commit-msg` also refuses a commit on a branch whose name is not `<type>/<feature>`, or that ends in six random
  characters, such as `feature/wizardly-darwin-fd0890` ([Worktrees](skills/PROJECT.md#worktrees)). Rename the branch
  with `git branch -m <type>/<feature>`. `dev`, `main` and a detached HEAD pass.
- `commit-msg` also refuses a commit on `dev` or `main` that is not the commit of a merge
  ([Branches and Merges](skills/PROJECT.md#branches-and-merges)):
  - On `dev`, the commit of `git merge --squash <branch>` and of a merge in progress pass.
  - On `main`, only the commit of a merge of `dev` passes.
  - A subject that starts with `FORCE: `, as `FORCE: fix: ...`, passes. Claude Code asks the user before
    an agent runs a `git commit` with `FORCE:` in its command line.
  - In the main checkout, an agent makes only the commit of a merge, on any branch.
  - The hooks see only a commit. They do not see a change of `dev` or `main` that makes none. The rules in
    [Branches and Merges](skills/PROJECT.md#branches-and-merges) forbid each of these for an agent:
    - A `git reset`, a `git branch -f` or a `git push . <commit>:dev`.
    - A merge that fast-forwards: `git merge <branch>` on `dev`, or `git merge dev` on `main`.
    - A commit on a detached HEAD that a rebase then puts on the branch.
  - `git merge --squash` leaves `SQUASH_MSG` until a commit or a `git reset`. If you drop a squash merge with
    `git restore`, run `git reset` too: if not, the next direct commit on `dev` passes.
- Two rulesets on GitHub hold the same rules there. `main takes only dev` lets `main` change only through a pull
  request that merges with a merge commit, and requires the `Source is dev` check of `main-source.yml`, which fails a
  pull request from another branch or a fork. It also refuses a force push to `main` and its deletion. `dev stays`
  refuses a force push to `dev` and its deletion.
  - Both rulesets let a repository admin bypass them, so these refusals apply only to a push that is not from an
    admin. The user can push to `dev` and `main` directly. An agent pushes with the user's credentials, so GitHub lets
    it bypass them too. The `pre-push` hook is the guard for agents.
  - `main takes only dev` also requires the builds and the tests to pass: the checks `Build ubuntu-latest`,
    `Build windows-latest` and `Build macos-latest` of `build.yml`, and `Test` of `test.yml`. A pull request to `main`
    cannot merge while one of them fails or did not run.
  - `dev` has no required check: a red build or test on `dev` does not stop the work there.
  - The ruleset holds the checks by the names of the jobs. If you rename a job or change the systems of the build,
    change the ruleset too.
  - `.github/rulesets/main.json` and `.github/rulesets/dev.json` are the two rulesets. GitHub does not read these
    files: change a ruleset in its file, then send the file. The first command lists the rulesets with their numbers:

    ```sh
    gh api repos/Konfus-org/Magic/rulesets
    gh api -X PUT repos/Konfus-org/Magic/rulesets/<number> --input .github/rulesets/main.json
    ```
- `commit-msg` also refuses a message that has a `Co-Authored-By:` line, or a line that starts with `Generated with`.
- `post-commit` closes the branch that a commit on `dev` in the main checkout merged. `dev` stays when it merges into
  `main`. It removes the worktree and deletes the branch. The ignored files of the worktree, such as build output, go
  with it.
  - A branch closes only when its files are the same as the files of the new commit. The final merge makes them the
    same.
  - A branch stays if it has no commit that the main checkout's branch lacks, or if its worktree has a change that is
    not committed.
  - A worktree in `.claude/worktrees` stays on a detached HEAD, because a session runs in it.
  - Each other branch at the same commit closes with it, such as a branch made from the merged branch with no commit
    of its own, or a backup of it.
- `pre-push` refuses a push from an agent to a branch other than `dev`, and a force push or a deletion of `dev`. It
  also refuses one with an option before it, such as `git -C <path> push`.
- `post-checkout`, `post-commit`, `post-merge` and `pre-push` run the Git LFS command of the same name.

## Tests

The commands that run the tests, and the rules for tests, are in [Tests](TESTS.md).
