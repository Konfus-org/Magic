# Project rules

The detail of the rules in the agent rules ([AGENTS.md](../../AGENTS.md)), and the index of the scripts. Read the
sections that the task needs.

## Slices

Work moves one slice at a time, and the conversation holds the plan. A swarm differs where the parallelize skill says.

| Size | What counts | Process |
| --- | --- | --- |
| Normal | Each request, a Small change (AGENTS.md) included | In plan mode up to the user's yes, unless the slice is in a plan that the user agreed to. Then each slice with the fast check, and the finish pass when the user says "finish" |
| Sweeping | A multi-file change to the architecture or the data flow | Never one task: a list of slices that you propose in the chat (the slice skill) |

- **One slice is one task.** A single slice is one branch in one worktree. The slices of an effort that run one
  after the other are commits on the effort's root branch, in the root's worktree. Only a slice that runs at the same
  time as another, as a swarm's worker does, gets its own branch and worktree, and merges into the root. No slice of
  an effort merges into the main checkout's branch ([Branches and Merges](#branches-and-merges)).
- **The fast check.** After each slice that changes code or assets, run `tools/Scripts/Validate.ps1 -Only Build`. A
  slice of docs, comments or tool files alone runs no build (Validation). For a changed shader, also
  read the log of one headless run that compiles it (the rendering skill, Verification loop). Then commit and start
  the next slice. A slice runs no tests, no QA, no screenshots, no visual tests and no review: these run one time,
  in the finish skill, when the user says "finish".
- **Slice size limit:** one logical change: one area or one seam between two, one runnable check that shows it
  works, and reviewable in about 15 minutes. The number of changed lines is not a limit. A request that needs "and"
  more than once, or a design doc first, is too big: say so and propose the split.
- **Check for drift.** Before each slice, check it against the goal and the decisions agreed in the conversation. Say
  so if it does not serve them.
- **Go on through the approved list.** Once a slice is in the root branch, start the next slice of the list that the
  user approved. When no approved slice is left, ask the user if you can finish (the finish skill). Never start a
  slice that the user did not approve.
- **Keep the context small.** Start the next slice in the same session while the context is below 40%, where the status
  line starts to warn. Otherwise give its brief to paste after `/clear`, and stop. When compacting, keep the slice list,
  the current slice, its worktree path, the files it changed and the QA size.

### QA size

The plan names the QA size of the branch, and the user's yes to the plan confirms it. The finish skill reads it.

| Size | What counts | Agent QA | Human QA |
| --- | --- | --- | --- |
| Small | Docs and tool files alone, or one code file with 20 changed lines or fewer, with no public API change and no new dependency | No | No |
| Medium | More than Small, with no behaviour that a person must try | Yes | No |
| Big | A new feature, a behaviour change that a person can run, play or see, or a change at the `Visual` level | Yes | Yes |

Human QA is the user's test of the branch, from a test sheet that the agent writes (the finish skill). The merge
guard lets a branch merge with no agent QA only when its diff is Small by the rule of this table (Agent hooks). The
guard counts only files and lines: the plan, not the guard, rules out a public API change or a new dependency.

## Modes

Every slice names its mode.

| Mode | For | Allowed | Not allowed |
| --- | --- | --- | --- |
| `spike` | Answering one question | Hard-coded values, copy-paste, no tests, no cleanup | Merging: the answer goes in the summary |
| `prototype` | Proving a feature works end to end | Hard-coded values behind one member, marked `// PROTO` | New abstractions, generic systems, work for later needs |
| `production` | Code a second feature already depends on | Everything the docs ask for | Anything hacky that the summary does not name |

`prototype` is the default. A prototype becomes `production` only when a second feature depends on it, in a slice of
its own.

Push back when the user polishes early: a refactor, rename, generalization or doc rewrite of `spike` or `prototype`
code that nothing depends on is named as a follow-up in the summary, not done in the current slice.

## Decisions

Check the premises of the request and look for an existing tool before you build. Hard-to-reverse decisions need an
explicit yes before you build on them: a public API, a file format, a new dependency or gem, and the architecture.
State the decision and the alternative, and put the decision and its reason in the commit message.

## Implement

State assumptions and decisions that a reviewer would question, as you make them. For a search across many files,
use a search subagent and keep only its answer.

- **Fix the siblings.** Fix the same bug in its copies (overloads, the same pattern elsewhere, the same step in
  another gem) in the same change.
- **Never edit generated code.** Change what generates it: the generator, the headers list, the csproj item.
- **Leave it cleaner than you found it** (the cleanup skill, Branch pass). Never touch another agent's in-flight
  work.

## When Blocked

- A build or test failure outside your files: stop and report it. Do not fix other agents' work.
- An ambiguity that changes the design: ask. Otherwise pick the reasonable reading and say which.
- The slice grows past its one logical change, needs files outside its scope, or runs past its time-box: stop and
  report what exists. The user decides to continue, split or drop it.
- The same fix has failed twice: stop and report. Do not try a third time.

## Simplest First

- **Remove before you add.** First look for code that the change makes unnecessary, and for a way to do the job by
  deleting, merging or reusing what exists.
- **Look for the elegant version.** Before writing, look for a better data shape, an existing service or .NET
  feature, or a reframing that makes the special cases disappear. Repeated branches, copied blocks or a pile of cases
  are a sign to stop and rethink.
- **Start from the obvious version.** Name the smallest change that could work: extend a method before making a new
  one, a local before a field. Build that, and add more only when a check fails without it.
- **No flags that steer behaviour.** No `bool` field or parameter that makes a method do something else, and no
  field that records what already happened (`_initialized`, `_isDirty`, `_skipNext`, `_hasWarned`). Write two
  methods, let the caller choose, or derive the answer from data that you already have. A field holds data that the
  type owns, never a mode.
- **No state that you can compute.** Never cache, mirror or track a value that can be read or worked out when
  needed, unless a measurement shows the cost.
- **Every new member has a caller in this slice.** No property, overload, option, setting, event or parameter for a
  later need. No property that only wraps a field, no interface or base type with one implementation, no type that
  forwards calls. Public API that a gem or game could use is the one exception.
- **Do not guard against what cannot happen.** No null check on a value that cannot be null, no `try`/`catch` that
  only logs or swallows, no fallback for a case that the code never reaches.
- **Pick the API shape by the call site.** Plain data in an initializer first; steps, a fluent chain or a builder
  only where [API shape](../CODE_STANDARDS.md#api-shape) says.
- **Name it for what it is.** Use the words that the code already uses ([Naming](../CODE_STANDARDS.md#naming)). No
  `Manager`, `Helper`, `Handler`, `Util`, `Info` or `Impl` names, and no `New`, `2` or `Internal` suffixes. If a name
  needs a comment to make sense, rename it. A long name is good when it is clear.
- **When the simple fix does not fit, say so.** If the code around it blocks the obvious change, stop and report
  that. Do not route around it with a flag, a special case or a parallel path.
- **Cut before you finish.** Once it works, read your diff as its reviewer, ask again for a more elegant solution,
  and delete everything that the slice runs without: members, parameters, flags, branches, checks, logging, comments.
  The smaller diff wins.

## Structure

- **Match the surrounding style.**
- **One responsibility each.** Split interfaces by what their user needs. Gems can depend on each other and reference
  one another. A gem throws when a dependency that it needs is not there.
- **Dependencies come from NuGet.** Never vendor or copy an external library. A port of a technique, with its
  licence, is allowed (the rendering skill).
- **Tests:** run the existing tests that cover what you changed. When a test is asked for with a fix, write it first
  and see it fail ([Tests](../TESTS.md)).

## Documentation Rules

- A doc says what a thing is and how to use it, in short plain sentences. No reasons, history or design decisions.
- No inventories: never list the files, gems, assets, settings or types in a folder.
- No copies of code: no member, option or default lists. Point to the code, `--help` or the settings class.
- Outside configuration files, name another gem by its role ("the GPU provider"), never by its name.
- Docs change in the same change as the code.

## Branches and Merges

This is a hard rule. Each agent, skill and worker obeys it. No skill or plugin overrides it.

- **One effort, one root branch.** An effort gets one root branch from the main checkout's branch before its first
  slice. Slices that run one after the other commit on the root. Each worker of a swarm branches from the root with
  `--track`, and merges back into the root. A request of one slice is its own branch and needs no root.
- **Commits are free.** Commit on your own branch as often as it helps. Commits, and merges into a root branch, need
  no stamp and no QA.
- **Pull, do not merge.** A branch can pull the main checkout's branch into itself at any time. Nothing merges into
  the main checkout's branch while the work goes on: not after a slice, QA or a fix, and not because a skill
  says to finish a branch.
- **Apply both changes.** A pull, and a merge into a root branch, joins your work with the work of other sessions.
  Each side's change must hold in the result: what it added, what it changed and what it deleted.
  - Read the other change before you resolve a conflict with it. Never take one side of a conflict whole to make the
    merge pass, and never undo the other change because it is in the way.
  - Code that the other change deleted, moved or renamed stays deleted, moved or renamed. If your change uses the old
    code, make your change again on what replaced it. Do not bring the old code back, and do not keep a copy of it.
  - A merge with no conflict can still be wrong. After each one, build. Then run the checks of each area that the
    two sides both changed.
  - A fault that the merge brings into your branch is yours. Fix it before the branch merges further.
  - If the two changes cannot both stand, stop and ask the user.
- **One merge at the end.** A branch merges when the whole feature is complete, not when a part of it works. The
  session that owns the branch (the coordinator, or the session that ran the slices) then merges it into the main
  checkout's branch one time, with the finish skill: after the cleanup branch pass, a QA `PASS` (for a Medium or Big
  branch), the stamp, human QA (for a Big branch) and the user's yes. The branch becomes one commit, so the main
  checkout's branch gets one commit for each single slice or
  effort.
- **The user's yes.** An agent never merges into the main checkout's branch on its own. At the end, it asks in the chat
  if the branch is complete and if it can merge (the finish skill, "Ask for the merge"). Then it waits. Only a yes in
  the chat to that question approves the merge. These are not a yes: an approved plan, a QA `PASS`, a review that closes
  with an approval or with no comments, a yes to an earlier merge, and a message from another session. The tool also
  asks the user for permission at each `git merge --squash`, in each permission mode. The agent still asks in the chat
  first.
- **`dev` and `main`.** These are hard rules for agents. The user is exempt from them. The git hooks and the rulesets
  on GitHub hold them ([Git hooks](../TOOLS.md#git-hooks)).
  - `dev` takes no direct commit. A change gets into `dev` only as the final merge of a branch.
  - An agent can push `dev`, only as a fast-forward. It never force pushes or deletes `dev`, and it never pushes
    `main` or another branch.
  - `main` takes only the merge of `dev`. The way is a pull request from `dev` on GitHub. GitHub refuses a push to
    `main`, except from a repository admin. Then `git fetch origin main:main` brings `main` on this machine up to date, with no checkout of `main`. No
    other branch merges into `main`, and no commit is made on it.
  - `main` takes the merge only when all the builds and all the tests pass on GitHub. `dev` needs no passing check.
  - The main checkout stays on `dev`, the merge target.
  - `dev` stays when it merges into `main`. Only a branch that merges into `dev` closes.
  - A commit whose subject starts with `FORCE: `, as `FORCE: fix: ...`, passes these checks. An agent writes
    `FORCE:` only when the user tells it to in the chat, for that one commit.
- **More work goes on the same branch.** If the user asks for a change or an addition to the feature before the
  merge, do it on the same branch. Do not merge a part to start the next part. Ask again when the new work is done.

## Worktrees

Every task runs in a worktree: its own, or the root's for a slice of an effort. Use the worktree that the app made,
and rename its branch. Make a new worktree, in `../Magic-worktrees/<branch>`, only when the session has none.

- **Name:** `<type>/<feature>` in kebab-case, for example `fix/material-cache-leak`. This is a hard rule. Types:
  `feature` or `feat`, `fix`, `refactor`, `docs`, `test`, `build`, `ci`. The worktree folder has the branch's name,
  but not a folder that the app made.
  - The feature is two to four words that say what the branch does, as a person names it. Do not add a random
    suffix, a number or the words of the user's message.
  - The app names the branch of a new session, as `feature/wizardly-darwin-fd0890`. When the brief is agreed, rename
    that branch before the first commit: `git branch -m <type>/<feature>`. Its folder keeps the name that the app
    gave it. A commit on a branch with a different name is refused ([Git hooks](../TOOLS.md#git-hooks)).
- **Start:** start the session from the repository's root, never from a folder in it. Title the session with the
  branch's name, as `fix/material-cache-leak`.
- **Other sessions:** other sessions change the same repository at the same time, each in its own worktree. Edit the
  file that the change belongs in, also when another session changes it too. The pull joins the two changes
  ([Branches and Merges](#branches-and-merges)).
- **End:** a branch closes when its work is in the main checkout's branch
  (the [tidy-worktrees skill](tidy-worktrees/SKILL.md), "After a merge").
- **Abandoned work:** if the user drops the task, leave the worktree and branch and say so.

## Status

Each agent posts its status in a `text` code block, as in this example. Put no other text in the block.

```text
[########------------]  40%  2/5 steps
Waiting on you: nothing
Doing: add the Status section
Next: update the parallelize skill
```

- **The bar:** 20 cells, `#` for done and `-` for not done. Then the percent and the count.
- **The count:** the steps of the agent's task list that are done, of all its steps. A coordinator counts the
  slices that merged into the root or answered, of all the approved slices.
- **The first line under the bar** is always `Waiting on you:`. Write `nothing` when nothing waits on the user.
- **When:** each time a step finishes, at least one time in about ten minutes of work, and at the end of each turn
  that leaves work open.
- **Closing lines:** the status comes before the closing lines that a skill requires, such as the `VERDICT:` lines
  of QA and the `SLICE:` line of a worker. Those lines stay last.

## Commits

The git hook writes `type: ` at the start of the subject, from the branch's type and the staged files
([Git hooks](../TOOLS.md#git-hooks)): `feature/` gives `feat`, each other branch type its own word, and a commit of
Markdown alone `docs`. For an agent, the `commit-msg` git hook refuses a subject that lacks the type or has a scope,
such as `fix(core): ` or `Core, Gems:`, and a co-author line. The Commits check on GitHub checks the subjects of all
commits on a push, also the user's.

## Validation

Validation means running what the change can affect. `tools/Scripts/AgentTaskComplete.ps1` picks the level from the
diff against the merge target:

| Level | For | Runs |
| --- | --- | --- |
| `Docs` | Markdown, comments, docstrings, and the tool files in `tools/Scripts/`, `.claude/`, `.githooks/` and `.github/` | Nothing. It only stamps the state |
| `Code` | Each other change of code or assets | The build, the tests, every sample project headless |
| `Visual` | A `.slang` file, or a file in a rendering gem, the graphics gem, the shader compiler gem, `src/Core/Graphics/` or `src/Core/Resources/Shaders/` | The build, the tests, a screenshot of every sample project to look at. It prints the paths of the screenshots, and that the visual tests must run (the rendering skill, The finish pass). Only this level runs the visual tests |

- An engine change is a change to code, shaders or assets that Magic builds or loads. A change to tools, scripts,
  docs, skills or comments is not an engine change. Only an engine change gets a run of Magic. A change of Markdown,
  comments or docstrings alone runs no build, no test and no run of Magic, at any step of the work. The check of a
  tool file is that tool on a small input.
- `-Change <level>` asks for a level by hand, only when the user asks for it.
- `tools/Scripts/AgentTaskComplete.ps1` formats, runs the steps of `tools/Scripts/Validate.ps1` that the level needs, and
  stamps the validated state. Run it one time, in the finish skill, when QA's fixes are in, on the branch that merges
  into the main checkout's branch: a single slice, or the root branch of an effort. Run it again only after a later edit
  or pull. A state already stamped at that level returns at once. After a pull with no conflict, it runs only the build.
- Merge into the main checkout's branch only once the script has stamped that exact state.
- The build must have no errors, and no warnings but those of unused or unreachable code (`Directory.Build.props`).
  Fix a warning at its cause. If a warning does not apply, say so in your summary. Do not suppress it.
- **Configuration:** build and run `Debug`. Measure and profile only in `Optimize`, never in `Debug`. The one
  exception is the frame budget of a Debug build (the rendering skill). Use `Release` only when the user asks for it.

## Commands

The scripts run under `pwsh` and Windows PowerShell ([Tools](../TOOLS.md)).

| Use | Command |
| --- | --- |
| Validate and stamp | `tools/Scripts/AgentTaskComplete.ps1` |
| Validate | `tools/Scripts/Validate.ps1` builds, runs the tests, runs every sample project headless, then screenshots each and prints the paths |
| Validate one step | `tools/Scripts/Validate.ps1 -Only Build`, `Test`, `Headless` or `Screenshot`, with `-Project` for one sample ([Tools](../TOOLS.md#validateps1)) |
| Run the app | `tools/Scripts/Run.ps1 -Project <project> -Headless -Commands 'wait loaded', <commands>, 'exit'`. It exits `2` at the first error |
| Take a screenshot | `tools/Scripts/Screenshot.ps1 -Project <project> -Commands <commands>`. It runs a project until its world loads and prints the screenshot's path. Use `-Domains` to reach what the samples do not show |
| Run one test project | `dotnet test --project tests/<Gem>.Tests/<Gem>.Tests.csproj` |
| Read a value while the app runs | The console command `query <setting>` |
| Measure against the frame budget | `tools/Scripts/FrameBudget.ps1 -Configuration <configuration>`, in a profiling turn ([Tools](../TOOLS.md#framebudgetps1)) |
| Take or release a profiling turn | `tools/Scripts/Profiling.ps1` (the [profiling skill](profiling/SKILL.md)) |
| The visual tests and the reference tools | [The rendering values](rendering/VALUES.md) |
| The user's review | `plannotator review --base <merge target>`. It opens the change as a diff in the user's browser and returns when they comment or approve. An approval or "no changes requested" ends the review. `plannotator sessions --json` lists the URL and the worktree of each open review |
| QA in a fresh context | The `qa` subagent |
| The final merge | `git merge --squash <branch>`, then `git commit -m "<type>: <subject>"`, each in a command of its own, in the main checkout |
| Is a branch's work in its merge target | `git merge-tree --write-tree <merge target> <branch>` prints the same tree as `git rev-parse "<merge target>^{tree}"` |
| Files that every slice can touch | `src/Magic.slnx`, `Directory.Packages.props`, `Directory.Build.props`, `Directory.Build.targets`, `AGENTS.md`, `docs/` |

- **Run Magic:** start Magic only with `tools/Scripts/Run.ps1`, or with `Screenshot.ps1` and `Validate.ps1`, which
  run it themselves. They name its window with the worktree's branch and the session's name, and end the run at a
  time limit. Do not start `Magic`, `Magic.exe` or `dotnet run` on the engine or a sample in another way. `Magic new`
  and `Magic --help` open nothing, so they are allowed.
- **Run slots:** the scripts that run Magic or the tests wait for a free run slot first, so only `MAGIC_RUN_SLOTS`
  runs (1 if not set) go at the same time, from all sessions. A `dotnet test` of one test project takes no slot: do
  not run all the tests in another way.
- **Profiling turns:** while another branch's profiling turn runs, the scripts that run Magic or the tests wait for
  it to end. On Windows, their builds and formats run at once, at idle priority. A `dotnet build` or test run is
  refused in that time: build with `tools/Scripts/Validate.ps1 -Only Build`.
- **Logs:** `Logs/` beside the Magic executable. Each run writes `Logs/<time>_<process id>.log`, and `query log`
  prints its path. A crash writes `Logs/<time>.crash`.

## Agent hooks

The agent hooks in `.claude/settings.json` refuse what breaks a rule, and each refusal says what to do. Also:

- Each session, and each `/clear` or compaction, starts with the checkout and its merge target in context. If the
  branch's name breaks the rule in [Worktrees](#worktrees), it also starts with the instruction to rename it.
- A `git merge` in the main checkout is refused until the branch has a stamp and a QA `PASS`. A branch whose diff is
  Small (QA size) needs no QA `PASS`. The guard reads the
  folder from a `git -C`, a `cd` or a `Set-Location` in the command.
- A `git merge --squash`, and a `git commit` with `FORCE:` in its command line, ask the user each time.
- An edit to a file in the main checkout is refused. Starting Claude Code with `MAGIC_ALLOW_MAIN_EDITS=1` allows it
  for that session. Only the user sets it.
- The status line shows the checkout's branch and how full the context is.
- A plan opens in plannotator for the user's approval.
- C# diagnostics reach you after each edit through the C# language server plugin.
