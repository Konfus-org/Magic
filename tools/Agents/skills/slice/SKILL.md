# Slice

The steps come first, then the rules of a slice. [AGENTS.md](../../../../AGENTS.md) says where each other section
that this skill names is.

1. **Take the slice** that the user asks for, or the next slice of a list that the user approved. If it is over the
   slice size limit (Slices), tell the user. Propose two to four smaller slices. Stop until the user selects one.
2. **Examine the request:**
   - Compare what it assumes with the code and the docs. If the direction is wrong, show the user the evidence before
     you do other work.
   - Check it for drift (Slices).
   - Before you add a component, dependency, file format or tool, look for one that exists and that people maintain
     well, and for a current language or framework feature. If one does the job better than the method in the
     request, tell the user.
   - Get the user's yes for a decision that is hard to reverse (Decisions).
3. **Write the brief.** Read only the code that the slice needs. Then write:

   ```markdown
   ## Slice: <verb + what the user can see or run>
   Mode: spike | prototype | production
   Time-box: <one session, or less>
   QA size: Small | Medium | Big

   Goal: <one sentence>
   Serves: <the larger goal that it helps>

   In scope: <the files and folders that it changes>
   Out of scope: <the next step that you will not do, by name>

   Works when: <one check: a command, a sample and what it shows, or a test name. It runs at the finish. For docs or
   comments alone: none>
   /goal (only when it fits): /goal <end state> - shown by the validate script (Commands) and QA
   in a fresh context returning VERDICT: PASS - <what must not change> - or stop after <n> turns
   ```

   Add the `/goal` line only when the slice needs many turns to get to an end state in the transcript. Do not add it
   when the slice needs decisions from the user. Give the reason in one sentence. Only the user can type the line.
4. **Agree on a plan.** A slice of a plan or a list that the user agreed to skips this step.
   1. Enter plan mode.
   2. Ask all the questions whose answer changes the path together, four or fewer, with the multiple-choice prompt
      of the tool.
   3. Write the brief, the list of slices and the QA size of the branch (QA size) in the plan file. The plan is the
      path that you will take, and the alternatives if there are any.
   4. Exit plan mode for the user's yes. Do not edit until the user agrees to the plan.

   The user's yes is the approval to build all that the plan covers, up to the user's review. Do not propose, plan
   or ask again for a slice or a step that the plan covers. Ask again only when the work leaves the plan: a decision
   that is hard to reverse, or scope that the plan did not name.

   For a sweeping change (Slices), the plan is a proposal. It gives:
   1. The method.
   2. The smallest version that can work, the alternatives, and why the selected one is the simplest.
   3. For a new thing, the libraries and tools that exist and that you examined.
   4. The assumption with the most risk, what you did not check, and what can change your recommendation.
   5. Code before and after, and a data-flow diagram in Mermaid (Diagrams, in the
      [ste-docs skill](../ste-docs/SKILL.md)).
5. **Build:**
   1. Find the branch:
      - A slice of an effort: the root branch.
      - A worker of a swarm: the branch that its prompt gives.
      - Other slices: the session's branch. Rename it (Worktrees).
   2. Build the slice. Check a position, height or size that you work out from data against the running app
      (a query, a probe or a screenshot) before a later step depends on it.
6. **Check fast, commit, go on.** Run the fast check (Slices), and no other check. Commit, post the status (Status),
   and start the next approved slice in the same worktree.
7. **Finish when the user says so.** When no approved slice is left, ask the user if you can finish. On the user's
   yes, or when the user says "finish", use the [finish skill](../finish/SKILL.md).

## Slices

Work moves one slice at a time, and the conversation holds the plan. A swarm differs where the parallelize skill says.

- **The plan and the user's yes.** Each request goes through plan mode up to the user's yes, a Small change too
  ("Agree on a plan"). A slice of a plan that the user agreed to starts with no wait. Never start a slice that the
  user did not approve.
- **A sweeping change** is a multi-file change to the architecture or the data flow. It is never one slice: propose
  a list of slices in the plan.
- **The fast check.** After each slice that changes code or assets, run the fast check of the project (Validation).
  A slice of docs, comments or tool files alone runs no build. Then commit. A slice runs no tests, no QA, no
  screenshots and no review: these run one time, in the finish skill, when the user says "finish".
- **Slice size limit:** one logical change: one area or one seam between two, one runnable check that shows it
  works, and reviewable in about 15 minutes. The number of changed lines is not a limit. A request that needs "and"
  more than once, or a design doc first, is too big: say so and propose the split.
- **Check for drift.** Before each slice, check it against the goal and the decisions agreed in the conversation. Say
  so if it does not serve them.
- **Keep the context small.** Start the next slice in the same session while the context is below 40%, where the
  status line starts to warn. Otherwise give its brief to paste after `/clear`, and stop. When compacting, keep the
  slice list, the current slice, its worktree path, the files it changed and the QA size.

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
dependency or module, and the architecture. State the decision and the alternative, and put the decision and its
reason in the commit message.

## Implement

State assumptions and decisions that a reviewer would question, as you make them. For a search across many files,
use a search subagent and keep only its answer.

- **Fix the siblings.** Fix the same bug in its copies (overloads, the same pattern elsewhere, the same step in
  another module) in the same change.
- **Never edit generated code.** Change what generates it.
- **Match the surrounding style.**
- **One responsibility each.** Split interfaces by what their user needs.
- **Tests:** do not write a new test unless the user asks. When a test is asked for with a fix, write it first and
  see it fail.
- **Keep the change small:** Simplest First, in the [cleanup skill](../cleanup/SKILL.md#simplest-first).

## When Blocked

- A build or test failure that the merge target has without your change: stop and report it. Do not fix the work of
  another session.
- An ambiguity that changes the design: ask. Otherwise pick the reasonable reading and say which.
- The slice grows past its one logical change, needs files outside its scope, or runs past its time-box: stop and
  report what exists. The user decides to continue, split or drop it.
- The code around the change blocks the simple fix: stop and report that. Do not route around it with a flag, a
  special case or a parallel path.
- The same fix has failed twice: stop and report. Do not try a third time.

## Other sessions

Claude Code gives each session, and each subagent with `isolation: "worktree"`, its own worktree. It makes and
removes them. The skills and hooks do not make, require or remove a worktree.

- **Start:** start the session from the repository's root, never from a folder in it. Title the session with the
  branch's name.
- **Other sessions** change the same repository at the same time, each in its own worktree. Never edit, commit or
  run git in the worktree of another session. In your worktree, edit the file that the change belongs in, also when
  another session changes that file too. The pull joins the two changes (Branches and Merges).
- **Abandoned work:** if the user drops the task, leave the branch and say so.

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
