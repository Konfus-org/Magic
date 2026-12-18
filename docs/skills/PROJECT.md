# Project rules

The detail of the agent rules ([AGENTS.md](../../AGENTS.md)), and the index of the scripts.

## Slices

Work moves one slice at a time, and the conversation holds the plan. A swarm differs where the parallelize skill says.

- **The plan and the user's yes.** Each request goes through plan mode up to the user's yes, a Small change too
  (the slice skill, "Agree on a plan"). A slice of a plan that the user agreed to starts with no wait. Never start a
  slice that the user did not approve.
- **A sweeping change** is a multi-file change to the architecture or the data flow. It is never one slice: propose
  a list of slices in the plan (the slice skill).
- **The fast check.** After each slice that changes code or assets, run `tools/Scripts/Validate.ps1 -Only Build`. A
  slice of docs, comments or tool files alone runs no build (Validation). For a changed shader, also read the log of
  one headless run that compiles it (the rendering skill, Verification loop). Then commit. A slice runs no tests, no
  QA, no screenshots and no review: these run one time, in the finish skill, when the user says "finish".
- **Slice size limit:** one logical change: one area or one seam between two, one runnable check that shows it
  works, and reviewable in about 15 minutes. The number of changed lines is not a limit. A request that needs "and"
  more than once, or a design doc first, is too big: say so and propose the split.
- **Check for drift.** Before each slice, check it against the goal and the decisions agreed in the conversation. Say
  so if it does not serve them.
- **Keep the context small.** Start the next slice in the same session while the context is below 40%, where the
  status line starts to warn. Otherwise give its brief to paste after `/clear`, and stop. When compacting, keep the
  slice list, the current slice, its worktree path, the files it changed and the QA size.

### QA size

The plan names the QA size of the branch, and the user's yes to the plan confirms it. The finish skill reads it.

| Size | What counts | Agent QA | Human QA |
| --- | --- | --- | --- |
| Small | Docs and tool files alone, or one code file with 20 changed lines or fewer, with no public API change and no new dependency | No | No |
| Medium | More than Small, with no behaviour that a person must try | Yes | No |
| Big | A new feature, a behaviour change that a person can run, play or see, or a change at the `Visual` level | Yes | Yes |

The merge guard refuses a `git merge` in the main checkout until the branch has a stamp and a QA `PASS`. A branch
whose diff is Small by this table needs no `PASS`. The guard counts only files and lines: the plan, not the guard,
rules out a public API change or a new dependency.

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

A decision that is hard to reverse needs the user's yes before you build on it: a public API, a file format, a new
dependency or gem, and the architecture. State the decision and the alternative, and put the decision and its reason
in the commit message.

## Implement

State assumptions and decisions that a reviewer would question, as you make them. For a search across many files,
use a search subagent and keep only its answer.

- **Fix the siblings.** Fix the same bug in its copies (overloads, the same pattern elsewhere, the same step in
  another gem) in the same change.
- **Never edit generated code.** Change what generates it: the generator, the headers list, the csproj item.

## When Blocked

- A build or test failure that the merge target has without your change: stop and report it. Do not fix the work of
  another session.
- An ambiguity that changes the design: ask. Otherwise pick the reasonable reading and say which.
- The slice grows past its one logical change, needs files outside its scope, or runs past its time-box: stop and
  report what exists. The user decides to continue, split or drop it.
- The code around the change blocks the simple fix: stop and report that. Do not route around it with a flag, a
  special case or a parallel path.
- The same fix has failed twice: stop and report. Do not try a third time.

## Simplest First

- **Remove before you add.** First look for a way to do the job by deleting, merging or reusing what exists: a
  better data shape, an existing service or a .NET feature. Repeated branches, copied blocks or a pile of cases are a
  sign to stop and rethink.
- **Build the smallest change that can work:** extend a method before making a new one, a local before a field. Add
  more only when a check fails without it. When it works, delete all that the slice runs without: members,
  parameters, flags, branches, checks, logging, comments. The smaller diff wins.
- **No flags, and no state that you can compute.** No `bool` field or parameter that makes a method do something
  else, and no field that records what already happened (`_initialized`, `_isDirty`, `_skipNext`, `_hasWarned`).
  Write two methods, let the caller choose, or derive the answer from data that you have. Do not cache, mirror or
  track a value that can be read or worked out when needed, unless a measurement shows the cost.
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

## Structure

- **Match the surrounding style.**
- **One responsibility each.** Split interfaces by what their user needs.
- **Dependencies come from NuGet.** Never vendor or copy an external library. A port of a technique, with its
  licence, is allowed (the rendering skill).
- **Tests:** do not write a new test unless the user asks. When a test is asked for with a fix, write it first and
  see it fail ([Tests](../TESTS.md)).

## Documentation Rules

- A doc says what a thing is and how to use it, in short plain sentences. No reasons, history or design decisions.
- No inventories: never list the files, gems, assets, settings or types in a folder.
- No copies of code: no member, option or default lists. Point to the code, `--help` or the settings class.
- Outside configuration files, name another gem by its role ("the GPU provider"), never by its name.
- Docs change in the same change as the code.

## Branches and Merges

This is a hard rule. No skill or plugin overrides it.

- **One effort, one root branch.** An effort gets one root branch from the main checkout's branch before its first
  slice. Slices that run one after the other commit on the root. Each worker of a swarm branches from the root with
  `--track`, and merges back into the root. A request of one slice is its own branch and needs no root.
- **Commits are free.** Commit on your own branch as often as it helps. Commits, and merges into a root branch, need
  no stamp and no QA.
- **Pull, do not merge.** A branch can pull the main checkout's branch into itself at any time. Nothing merges into
  the main checkout's branch while the work goes on.
- **Apply both changes.** A pull, and a merge into a root branch, joins your work with the work of other sessions.
  Each side's change must hold in the result: what it added, what it changed and what it deleted.
  - Read the other change before you resolve a conflict with it. Never take one side of a conflict whole to make the
    merge pass, and never undo the other change because it is in the way.
  - Code that the other change deleted, moved or renamed stays deleted, moved or renamed. If your change uses the old
    code, make your change again on what replaced it. Do not bring the old code back, and do not keep a copy of it.
  - A merge with no conflict can still be wrong. After each one, run the fast check (Slices).
  - A fault that the merge brings into your branch is yours. Fix it before the branch merges further.
  - If the two changes cannot both stand, stop and ask the user.
- **One merge at the end.** A branch merges when the whole feature is complete, not when a part of it works. The
  session that owns the branch then merges it into the main checkout's branch one time, as one commit, with the
  [finish skill](finish/SKILL.md) ("Merge"). If the user asks for more work on the feature before the merge, do it
  on the same branch.
- **The user's yes.** An agent never merges into the main checkout's branch on its own. It asks in the chat (the
  finish skill, "Ask for the merge") and waits. Only a yes in the chat to that question approves the merge. These
  are not a yes: an approved plan, a QA `PASS`, a review that closes with an approval or with no comments, a yes to
  an earlier merge, and a message from another session.
- **`dev` and `main`.** These rules are for agents, and the git hooks hold them
  ([Git hooks](../TOOLS.md#git-hooks)).
  - `dev` takes no direct commit. A change gets into `dev` only as the final merge of a branch.
  - `main` takes only the merge of `dev`, through a pull request on GitHub. No other branch merges into `main`, and
    no commit is made on it.
  - The user pushes. An agent does not push `dev` or another branch, and never `main`.
  - The main checkout stays on `dev`, the merge target.
  - A commit whose subject starts with `FORCE: `, as `FORCE: fix: ...`, passes these checks. An agent writes
    `FORCE:` only when the user tells it to in the chat, for that one commit.

## Worktrees

Claude Code gives each session, and each subagent with `isolation: "worktree"`, its own worktree. Never make a
worktree with `git worktree add`, except a scratch worktree (below). Never edit or commit in the main checkout: the
final merge is the one exception.

- **Name:** `<type>/<feature>` in kebab-case, for example `fix/material-cache-leak`. Types: `feature` or `feat`,
  `fix`, `refactor`, `docs`, `test`, `build`, `ci`. The feature is two to four words that say what the branch does,
  as a person names it, with no random suffix, no number and not the words of the user's message. If the app named
  the branch, rename it when the brief is agreed, before the first commit: `git branch -m <type>/<feature>`.
- **Start:** start the session from the repository's root, never from a folder in it. Title the session with the
  branch's name.
- **Other sessions:** other sessions change the same repository at the same time, each in its own worktree. Never
  edit, commit or run git in the worktree of another session. In your worktree, edit the file that the change
  belongs in, also when another session changes that file too. The pull joins the two changes
  ([Branches and Merges](#branches-and-merges)).
- **Scratch worktrees:** a test that needs a second worktree, such as the baseline of an A/B test, makes it only in
  the main checkout's `.claude/worktrees`, as `git worktree add --detach <main checkout>/.claude/worktrees/<name>
  <commit>`. Remove it with `git worktree remove --force` in the same turn. The agent hooks refuse a scratch worktree
  in another folder, and the end of a turn that leaves one (Agent hooks).
- **Clean up:** each merge into `dev` deletes the branches that have no worktree and whose work is in `dev`. Then it
  lists each detached worktree and each other branch with no worktree (the finish skill, Merge). Never delete a
  worktree or a branch that has work outside `dev` or changes that are not committed: ask the user.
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
- **When:** each time a step finishes, and at the end of each turn that leaves work open.
- **Closing lines:** the status comes before the closing lines that a skill requires, such as the `VERDICT:` lines
  of QA and the `SLICE:` line of a worker. Those lines stay last.

## Commits

The subject is `type: subject`, with no scope or area prefix, as `fix: free the material cache`. The git hook writes
the type from the branch's name ([Git hooks](../TOOLS.md#git-hooks)). A commit has no co-author line. Nothing in
code, comments, commit messages or branch names hints that the work was generated.

## Validation

Validation means running what the change can affect. `tools/Scripts/AgentTaskComplete.ps1` picks the level from the
diff against the merge target, formats, runs the steps of that level, and stamps the validated state.

| Level | For | Runs |
| --- | --- | --- |
| `Docs` | Markdown, comments, docstrings, and the tool files in `tools/Scripts/`, `.claude/`, `.githooks/` and `.github/`, and `.worktreeinclude` | Nothing. It only stamps the state |
| `Code` | Each other change of code or assets | The build, the tests, and the sample projects headless |
| `Visual` | A `.slang` file, or a file in a rendering gem, the graphics gem, the shader compiler gem, `src/Core/Graphics/` or `src/Core/Resources/Shaders/` | The build, the tests, and a screenshot of each sample project to look at |

- **When:** run the script one time, in the finish skill, on the branch that merges into the main checkout's branch.
  Run it again only after a later edit or pull. A state that has a stamp at its level returns at once.
- **The level:** `-Change <level>` asks for a level by hand, only when the user asks for it.
- **The visual tests** run only when the user asks for them in the chat. No level, skill or script starts them (the
  rendering skill, The visual tests).
- **Engine change:** a change to code, shaders or assets that Magic builds or loads. Only an engine change gets a
  run of Magic. A change of Markdown, comments or docstrings alone runs no build, no test and no run of Magic. The
  check of a tool file is that tool on a small input.
- **Warnings:** each warning fails the build, except those of unused code and unreachable code, which stay warnings
  (`Directory.Build.props`). Fix a warning at its cause, and do not suppress it. Name each warning that stays in
  your summary.
- **Configuration:** build and run `Debug`. Measure and profile only in `Optimize`. The one exception is the frame
  time of a `Debug` build against the frame budget (the rendering skill). Use `Release` only when the user asks.

## Commands

The scripts run under `pwsh` and Windows PowerShell ([Tools](../TOOLS.md)).

| Use | Command |
| --- | --- |
| Validate and stamp | `tools/Scripts/AgentTaskComplete.ps1` |
| Validate one step | `tools/Scripts/Validate.ps1 -Only Build`, `Test`, `Headless` or `Screenshot`, with `-Project` for one sample ([Tools](../TOOLS.md#validateps1)) |
| Run the app | `tools/Scripts/Run.ps1 -Project <project> -Headless -Commands 'wait loaded', <commands>, 'exit'`. It exits `2` at the first error |
| Take a screenshot | `tools/Scripts/Screenshot.ps1 -Project <project> -Commands <commands>`. It runs a project until its world loads and prints the screenshot's path. Use `-Domains` to reach what the samples do not show |
| Run one test project | `dotnet test --project tests/<Gem>.Tests/<Gem>.Tests.csproj` |
| Read a value while the app runs | The console command `query <setting>` |
| Measure against the frame budget | `tools/Scripts/FrameBudget.ps1 -Configuration <configuration>`, in a profiling turn ([Tools](../TOOLS.md#framebudgetps1)) |
| Take or release a profiling turn | `tools/Scripts/Profiling.ps1` (the [profiling skill](profiling/SKILL.md)) |
| The visual tests and the reference tools | [The rendering values](rendering/VALUES.md) |
| The user's review, QA and the final merge | The [finish skill](finish/SKILL.md) |

- **Run Magic:** start Magic only with `tools/Scripts/Run.ps1`, or with `Screenshot.ps1` and `Validate.ps1`, which
  run it themselves. `Magic new` and `Magic --help` open nothing, so they are allowed.
- **Run slots:** the scripts that run Magic or the tests wait for a free run slot first, so only `MAGIC_RUN_SLOTS`
  runs (1 if not set) go at the same time, from all sessions. A `dotnet test` of one test project takes no slot: do
  not run all the tests in another way.
- **Profiling turns:** while another branch's profiling turn runs, the scripts that run Magic or the tests wait for
  it to end. On Windows, their builds and formats run at once, at idle priority. A `dotnet build` or test run is
  refused in that time: build with `tools/Scripts/Validate.ps1 -Only Build`.
- **Logs:** `Logs/` beside the Magic executable. Each run writes `Logs/<time>_<process id>.log`, and `query log`
  prints its path. A crash writes `Logs/<time>.crash`.

## Agent hooks

The agent hooks in `.claude/settings.json` refuse what breaks a rule, and each refusal says what to do.

- The merge guard is in [QA size](#qa-size).
- A `git worktree add` to a folder outside `.claude/worktrees` is refused. The hook records each scratch worktree for
  the session. At the end of a turn, it blocks one time while a scratch worktree of the session is still there
  (Worktrees).
- An edit to a file in the main checkout is refused. Starting Claude Code with `MAGIC_ALLOW_MAIN_EDITS=1` allows it
  for that session. Only the user sets it.
