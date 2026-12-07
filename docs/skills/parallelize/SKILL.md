# Parallelize

| Term | Meaning |
| --- | --- |
| swarm | Workers that build slices at the same time for one coordinator. |
| coordinator | The session that plans a swarm, gives slices to its workers and merges the root branch. |
| worker | A session that a coordinator starts: a coder that builds one slice. |

An effort is a swarm when the user asks for one, or when its list has four or more slices that do not depend on each
other. A smaller effort runs one slice after the other (the slice skill).

You are the coordinator. You plan the slices, give them to workers, merge their branches into the root, keep the user
informed and finish the root. You do not write code. After the user approves the plan, work like `/goal`: start
workers until the goal is met. Do not ask the user if you must continue.

- Do not give the user a button, a choice or a question that starts work. If the work helps the goal, start it. If
  not, put it in the notes for the user ([Plan](#plan)).
- Only you ask the user. Before the plan, ask all the questions together ([Ask](#ask)). During the swarm, give the
  user one item of the queue at a time ([The queue for the user](#the-queue-for-the-user)).

## Each turn

Do these steps in this order:

1. Read the state of each slice ([Read the state](#read-the-state)).
2. For each worker that stopped, do what its `SLICE:` line asks ([Stopped workers](#stopped-workers)).
3. Give the next profiling turn ([Profiling turns](#profiling-turns)).
4. If nothing waits for the user, give the user the next item of the queue.
5. Start each slice that is ready ([Start](#start)).
6. If each slice merged into the root or answered, go to [Clean up and QA the root](#clean-up-and-qa-the-root),
   [Finish the root](#finish-the-root) or [The final report](#the-final-report).
7. If a worker stopped or something changed, post the status ([Status](#status)). It is the last text of the turn.
8. If workers still run, end the turn and wait for them.

## Ask

Enter plan mode. Do the "Understand the problem" step of the [kickoff skill](../kickoff/SKILL.md). Then ask these
together, as "Agree on a plan" of the [slice skill](../slice/SKILL.md) says:

- The questions of the kickoff skill.
- The decisions that each slice depends on (PROJECT.md "Decisions").
- How many workers can run at the same time. The default is 3.
- If the user did not set them, the permission flags of the workers: `--permission-mode auto`, or
  `--allowedTools <list>`. Do not use plan mode for a worker.

## Split

A slice of a swarm is what a coder writes and builds in one run of one hour. Give each slice:

- Its mode and its check.
- Its scope: the files and folders that it changes.
- The slices that it waits for.

Keep each task of a list from the user as a task. Split a task only to fit the hour, and say so.

## Plan

1. Show the plan for approval: write it in the plan file of plan mode and exit plan mode. A yes approves each slice,
   each follow-up that helps the goal ([Follow-ups](#follow-ups)), and the close of each worker. It does not approve
   the merge into the main checkout's branch (Branches and Merges). With the plan, give this line to paste. Make
   `<n>` eight times the number of slices, plus 20.
   `/goal every slice of the swarm has merged into the root or answered, the root is in the user's review, and the final report is given, as the chat shows, or stop after <n> turns`
2. After the yes, make the root branch, `<type>/<effort>`, from the main checkout's branch in its own worktree. In
   the main checkout, run `git worktree add ../Magic-worktrees/<type>/<effort> -b <type>/<effort>`. Each slice
   branches from the root with `--track`, as `<type>/<effort>-<slice>`. Do not put a slice under the name of the
   root.
3. Write the plan to `agent-swarm/<effort>.md` in `git rev-parse --git-common-dir`. Only you write it. Keep it short.
   When something changes, change only that line. It has:
   - The goal in three lines, the decisions, the root, the worker limit, the permission flags and the models
     ([Models](#models)).
   - A table of the slices: branch, mode, model, check, scope, waits for, session ID, state.
   - The queue for the user and the profiling queue.
4. Write the notes for the user to `agent-swarm/<effort>-notes.md`: hacks, known issues, trade-offs, decisions that
   you made, follow-ups that you did not do. Add each note at the end. Read this file only for the final report.

## Start

A slice is ready when these conditions are true:

- Each slice that it waits for merged into the root or answered.
- No slice that is not merged changes the same files or module.
- Fewer workers run than the limit.

Start the spike with the most risk alone, unless the user says that the risk is known.

To start a worker, make a UUID for its session and write it in the plan. From the repository root, in bash, run this
in the background:

`timeout -k 10 1h claude -p "<prompt>" --session-id <UUID> --model <model> --effort <effort> <permission flags> --output-format json < /dev/null`

The prompt is the line below with the values of the slice. Do not write the rules of a worker in it:
[WORKER.md](WORKER.md) has them. Each brief names one check, the cheapest command that shows that the slice works.

```text
Read docs/skills/parallelize/WORKER.md and follow it.
<the brief, in the format of the slice skill>
Branch: <branch>. Root: <root>. Decisions: <decisions>. Other slices that run: <each slice and its scope>.
```

To send a message to a worker, run the same command with `--resume <UUID> "<message>"` in place of `--session-id`.
Keep the same `--model`. When the worker stops, its result comes to you as a new turn.

### Models

This is a hard rule.

| Worker | Model and effort |
| --- | --- |
| A coder or a fix | `--model sonnet --effort medium` |
| A coder of a slice that the plan marks hard, such as shader or renderer work | `--model opus --effort medium` |
| QA, the `qa` subagent | `opus`, set in its agent file |

Give `--model` on each `claude -p`, also with `--resume`, and to each background agent, and never give a worker a Fable
or Mythos model, also when you run on one, and also for a hard slice: `.claude/hooks/guard-worker-model.sh` refuses such
a `claude -p`. Copy the table and this rule into each plan and each handoff.

Mark a slice hard in the plan before you start it. If a coder on `sonnet` fails a slice two times, mark the slice
hard.

## Read the state

Read the state of each slice from the plan and from git, not from memory. Copy each `SLICE:` line into the plan.
After a restart or a compaction, make the picture again from the plan and git.

## Stopped workers

Do what each stopped worker needs, by its state:

| State | Do this |
| --- | --- |
| `done` | Merge it into the root (below). |
| `answered` | Do [Follow-ups](#follow-ups). |
| `conflict` or `broken`, from your merge | Resume the coder with the reason: "Pull the root into your branch, apply both changes (Branches and Merges), fix the build, commit, and end with `done`." |
| `blocked` | Add its proposal and its questions to the queue for the user. If the block is a failure with a cause that is not proved, first start a spike that finds the cause. Give the user the choice of a fix only with that cause. |
| `needs-profiling` | Add it to the profiling queue. |
| `profiling-done` | End its turn. Resume it with "Continue your slice." |
| `too-big`, or the run got to its time limit | Kill the processes that it started (the [timeouts skill](../timeouts/SKILL.md)). If the profiling turn of another worker ran during its run, resume it one time. If not, split the slice into slices that each fit in one hour. Start the first on the same branch and worktree. |
| No `SLICE:` line | If the slice merged, do [Follow-ups](#follow-ups). If not, resume it one time with "Continue your slice." If it stops without the line again, it is too big. |

### Merge a done slice

Merge one slice at a time, fixes first. In the worktree of the root:

1. Run `git merge --no-ff <slice>`. If there is a conflict, run `git merge --abort`, and make the slice `conflict`.
2. Run `tools/Scripts/Validate.ps1 -Only Build`, if the slice changes a file that Magic builds or loads (PROJECT.md
   "Validation"). If it fails, run `git reset --keep ORIG_HEAD`, and make the slice `broken`, with the error.
3. If it builds, run `git worktree remove`, then `git branch -d`. Then do [Follow-ups](#follow-ups).

### Profiling turns

Only profiling waits for a turn. Give the turns one at a time, in the order of the queue. Resume the first coder
with "Your profiling turn starts now." The turn ends when that coder stops. If it stopped without a release, run
`tools/Scripts/Profiling.ps1 -Release` in its worktree.

## Status

Post the status each time a worker stops, and each time something else changes. It is the last text of the turn. Do
not write other text about the turn. Use the block of PROJECT.md "Status" with these lines. Send a notification
where the tool can.

```text
[#########-----------]  44%  4/9 slices merged or answered
Waiting on you: QA's issues (2 more in the queue)
Reported: search: done, merged into the root - added the index and the query box
In flight (2): export (profiling), undo (building)
In the root (4/9): sign-in, settings page, file import, search
Next: history, once undo merges
```

`Reported:` has one line for each worker that stopped in this turn: its slice, its state, what you did with it, and
its `NOTE`.

### The queue for the user

The queue has the questions, the issues from QA and the user's review of the root, in the order that they come.

- Give only the first item. Give the next item only when the user finished the first.
- Ask with the multiple-choice prompt of the tool, with four questions or fewer in one prompt, as the worker wrote
  them.
- Do not answer a design question for the user.
- When the user answers, resume the worker.
- Do not put a question in the status.
- When the check of a fix is the user's eye, such as the look of a picture, merge all such fixes into the root
  first. Then show them one time: open Magic in a window for the user with `tools/Scripts/Run.ps1`, at the view that
  shows the fixes.

## Follow-ups

When a slice merges or answers, compare the plan with the result:

- Add each follow-up that helps the goal as a slice. Put the other follow-ups and the notes of the worker in the
  notes file.
- Do not add more slices than two times the number that the user approved.
- You can put slices in a new order or split them without a question.
- Add a question to the queue before you drop a slice or change a decision. Do the same before you take a follow-up
  that needs a decision that is hard to reverse.
- If a ready slice is in the same area, you can resume the same coder with it. Do this only while the coder built
  fewer than three slices and its `CONTEXT` is less than half.

## Clean up and QA the root

Do this for each swarm, when each slice merged or answered. Add no check, test run or validation that this skill
does not name.

1. Start the branch pass of the [cleanup skill](../cleanup/SKILL.md) on the root as a fix slice. Its brief sets the
   scope to `git diff <main checkout's branch>...<root>`.
2. When it merged, run the `qa` subagent on the root's worktree, with the root, the main
   checkout's branch and the brief of each slice. Do not use a `claude -p` worker for QA: it records no verdict.
3. Add each `REJECT:` line and each `critical` and `high` issue as a fix slice, without a question. Its brief is the fix
   of the cause. When those fixes merged, run QA again, until it gives `VERDICT: PASS`.
4. Put the `medium` and `low` issues in the queue for the user as multiple-select questions, the most severe first.
   Give the rank, the place and the suggested fix of each issue. Add each issue that the user selects as a fix
   slice. Put the others in the notes.

## Finish the root

When QA gives `PASS`, use the [finish skill](../finish/SKILL.md) on the root yourself, in its worktree. The root
has the QA size of the plan: a Big root also gets human QA.

- Its cleanup and QA are done, unless a fix changed the root. A pull with no conflict needs no new QA.
- Make each comment of the user's review a fix slice.
- Only the user's yes in the chat to the finish skill's question approves the merge of the root. Never merge the
  root before that yes.

## The final report

Close each worker that still runs. Run the [tidy-worktrees skill](../tidy-worktrees/SKILL.md). Then give the user:

- Each slice, its commits and what it changed, one line each.
- The hacks that stay, such as `// PROTO` code.
- The known issues, the QA issues that are not fixed, and what nobody checked.
- The trade-offs of the solution, and the alternatives.
- The follow-ups that you did not do, with the reason for each.
- All else that the user must know, such as a decision that you made for the user.

Do not offer to start any of these. Then delete the plan and the notes file.
