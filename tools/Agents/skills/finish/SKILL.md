# Finish

[AGENTS.md](../../../../AGENTS.md) says where each section that this skill names is. The rules of a branch and its
merge come after the steps. Do the steps one time for all the slices of
the branch. Do not run other checks between the steps.

1. **Pull.** Commit your work on the branch. Pull the main checkout's branch into it:
   `git merge <main checkout's branch>`. Apply both changes (Branches and Merges).
2. **Clean up.** Do the branch pass of the [cleanup skill](../cleanup/SKILL.md), and commit. Do it for each branch,
   also a small one or a change of docs alone.
3. **Get agent QA,** for a Medium or Big branch (QA size). A Small branch skips this step: run the "Works when" check
   of each of its slices yourself, and fix what fails.
   1. Start the `qa` subagent. Give it the worktree, the main checkout's branch and the brief of each slice.
   2. Ask the user about the `ASK:` lines together, with the multiple-select prompt. Each one that the user selects
      is an issue.
   3. Fix each `REJECT:` line and each issue at its cause, and commit. Then get QA again, and give it the `ASK:` lines
      that the user declined. Do this until QA gives `VERDICT: PASS`.
4. **Validate.** Run the validate script (Validation, Commands). Open each screenshot that the script printed and
   examine it. If the change shows only where those screenshots do not go, take a screenshot there (Commands).
5. **Get human QA,** for a Big branch (QA size). Medium and Small branches skip this step.
   1. Write a test sheet in the chat, in a numbered list: the command that starts each test (Commands,
      "Run the app"), the steps to do, what the user must see, and the edge cases to try.
      Test only what the branch changed.
   2. Stop and wait for the user's result.
   3. Fix each fault that the user reports at its cause, commit, and validate again. Then give the user the steps to
      test again. A fix of more than about 100 lines gets agent QA again.
   4. Go on when the user says that the test passes.
6. **Write the summary:**
   - What changed and why. Give the reason for each hunk where it is not clear. Keep the cleanup hunks apart from the
     fix. For a root branch, one line for each slice.
   - The QA size, the level that the script validated at, the result of human QA, your assumptions, and what you did
     not check. For a visual change, what the screenshots show.
   - Each type, member, field and parameter that you added, and the caller that needs it. Remove each one that has no
     caller (Simplest First).
   - The next work that you propose, in one line.
7. **Start the user's review.** From the worktree, run `plannotator review --base <main checkout's branch>` in the
   background, and wait for it with its time limit (the [timeouts skill](../timeouts/SKILL.md)). If it stops before
   the user decides, run it again. The comments of the user stay.
8. **Address the comments.** Address all the comments of the round. If you do not address a comment, give the
   evidence. Commit, validate one time for the round, and start again at the summary.
9. **Ask for the merge.** When the user's review closes with an approval or with no comments, ask in the chat: "Is
   `<branch>` complete? Can I merge it into `<main checkout's branch>`?" Stop and wait for the user's yes (Branches
   and Merges).
   - If the user asks for more work on the feature, do it. Then start again at the pull.
   - If the yes comes while the user's review is open, stop the review.
10. **Merge,** after the yes:
    1. If the main checkout's branch moved, pull and validate again. Do not get QA again.
    2. Record the commit of the branch with `git rev-parse <branch>`.
    3. Write the commit message to a file that is not in the repository: a subject `<type>: <subject>` for all the
       work of the branch, and its decisions in the body.
    4. If the session runs in a worktree that it entered with `EnterWorktree`, leave it with `ExitWorktree` and
       `keep`. While the session is in a worktree, the app refuses a git command that names a different checkout.
    5. Run `git -C <main checkout> merge --squash <branch>`, then `git -C <main checkout> commit -F <file>`, each in
       a command of its own, one time.
    6. If the app still refuses the two commands, give them to the user, each in a block of its own. Then stop until
       the user says that they ran. Do not change the main checkout's branch in a different way. Do not give the
       merge to a different session, unless the user tells you to.
    7. Make sure that `git diff <main checkout's branch> <the commit that you recorded>` prints nothing. If it prints
       a difference, stop and tell the user. The branch stays while a worktree holds it: a later merge deletes it
       after Claude Code removes the worktree (Worktrees).
    8. If the commit listed branches with work outside the main checkout's branch, ask the user about them in one question. Do not delete
       one yourself.
11. **Propose the next slice or effort** in one line, and stop. Do not start it.

## Branches and Merges

This is a hard rule. No skill or plugin overrides it. The rules of the project for its own branches are in
PROJECT.md (Branches and Merges).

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
  "Merge" step. If the user asks for more work on the feature before the merge, do it on the same branch.
- **The user's yes.** An agent never merges into the main checkout's branch on its own. It asks in the chat ("Ask
  for the merge") and waits. Only a yes in the chat to that question approves the merge. These are not a yes: an
  approved plan, a QA `PASS`, a review that closes with an approval or with no comments, a yes to an earlier merge,
  and a message from another session.
