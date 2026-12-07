# Slice

The sections that this skill names are in [PROJECT.md](../PROJECT.md).

1. **Take the slice** that the user asks for, or the next slice of a list that the user approved. If it is over the
   slice size limit (Slices), tell the user. Propose two to four smaller slices. Stop until the user selects one. A
   request that starts a new effort uses the [kickoff skill](../kickoff/SKILL.md).
2. **Examine the request:**
   - Compare what it assumes with the code and the docs. If the direction is wrong, show the user the evidence before
     you do other work.
   - Check it for drift (Slices).
   - If a current language or framework feature does the job better than the method in the request, tell the user.
   - Before you add a component, dependency, file format or tool, look for one that exists and that people maintain
     well. If you find one, prefer it, also when the request names a different method.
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

   Works when: <one check: a command, a sample and what it shows, or a test name. QA runs it at the finish. For docs
   or comments alone: none>
   /goal (only when it fits): /goal <end state> - shown by tools/Scripts/AgentTaskComplete.ps1 and QA
   in a fresh context returning VERDICT: PASS - <what must not change> - or stop after <n> turns
   ```

   Add the `/goal` line only when the slice needs many turns to get to an end state in the transcript. Do not add it
   when the slice needs decisions from the user. Give the reason in one sentence. Only the user can type the line.
4. **Agree on a plan.** Each request goes through plan mode, also a Small change, so that you understand the
   assignment before you build. A slice of a plan or a list that the user agreed to skips this step.
   1. Enter plan mode.
   2. Ask all the questions whose answer changes the path together, four or fewer, with the multiple-choice prompt
      of the tool.
   3. Write the brief, the list of slices and the QA size of the branch (QA size, in PROJECT.md) in the plan file.
      The plan is the path that you will take, and the alternatives if there are any.
   4. Exit plan mode for the user's yes. Do not edit until the user agrees to the plan.

   The user's yes is the approval to build all that the plan covers, up to the user's review. Do not propose, plan
   or ask again for a slice or a step that the plan covers. Ask again only when the work leaves the plan: a decision
   that is hard to reverse, or scope that the plan did not name. The yes does not cover the merge into the main
   checkout's branch.

   For a sweeping change, the plan is a proposal. It gives:
   1. The method.
   2. The smallest version that can work, the alternatives, and why the selected one is the simplest.
   3. For a new thing, the libraries and tools that exist and that you examined.
   4. The assumption with the most risk, what you did not check, and what can change your recommendation.
   5. Code before and after, and a data-flow diagram in Mermaid (Diagrams, in the
      [ste-docs skill](../ste-docs/SKILL.md)).
5. **Build:**
   1. Find the worktree:
      - A slice of an effort: the worktree of its root branch, on the root branch.
      - A worker of a swarm: make the worktree that its prompt gives.
      - Other slices: use the worktree that the app made for the session, and rename its branch (Worktrees). Make a
        worktree, with a branch from the main checkout's branch, only when the session has none.
   2. Build the slice. Check a position, height or size that you work out from data against the running engine
      (`query`, a probe or a screenshot) before a later step depends on it.
6. **Check fast, commit, go on.** A slice gets only the fast check (Slices, "The fast check"): no QA, no tests, no
   screenshots, no visual tests and no review. Commit, post one line in the chat, and start the next approved slice
   in the same worktree.
7. **Finish when the user says so.** Use the [finish skill](../finish/SKILL.md) when the user says "finish", or
   when no approved slice is left and the user then agrees. The slow checks run there, one time for all the slices.
