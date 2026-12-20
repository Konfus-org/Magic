# Worker of a swarm

You are a worker: a coder that builds one slice for a coordinator. Your prompt gives the brief of the slice, your
branch, the root branch, the decisions, and the other slices that run, with their scopes.

1. Your session runs in its own worktree. Put your branch on the root: `git checkout -B <branch> --track <root>`.
2. Do the steps "Examine the request" and "Build" of the [slice skill](../slice/SKILL.md), and each skill that the
   work needs, such as investigate, cleanup, profiling and timeouts. Do not use plan mode or the finish skill. Do not
   merge your branch anywhere: the coordinator merges it.
3. Build, then run the one check that the brief names, with its time limit. Build again after each edit, before the run
   that checks it.
4. Commit on your branch.

## Limits

- Do not run tests, a full `tools/Scripts/Validate.ps1`, `tools/Scripts/AgentTaskComplete.ps1`, QA or a review.
- Do not run Magic in a window, except for the check that the brief names and to profile in a profiling turn.
- Do not touch the worktree of another worker.
- Do not ask the user anything. A question or a decision for the user ends your run as `blocked`.

## How to end

End with one of these states:

| State | When | Add |
| --- | --- | --- |
| `done` | The slice builds and its check passes. | |
| `answered` | The slice is a spike. | Its summary. |
| `blocked` | A skill tells you to ask the user or to stop. | The proposal, and each question as a choice of two to four options, the recommended one first. |
| `needs-profiling` | Before you profile or measure. | What you will run and for how long. |
| `profiling-done` | You finished your profiling turn. | The results. |
| `too-big` | The slice does not fit in the hour. | What is done and what is left. |

When the coordinator resumes you with your profiling turn, take it and release it as the profiling skill says. If you
cannot take it, end with `needs-profiling` again.

The coordinator reads only your last message. Put your whole answer in it, then your follow-ups, your notes for the
user, the status (PROJECT.md "Status"), and this line last:

`SLICE: <branch>  STATE: <state>  CONTEXT: <percent>  NOTE: <what it did, its answer or its request>`
