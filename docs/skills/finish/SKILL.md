# Finish

The sections that this skill names are in [PROJECT.md](../PROJECT.md). Do the steps one time for all the slices of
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
4. **Validate.** Run `tools/Scripts/AgentTaskComplete.ps1` (Validation). For a `Visual` level, open each screenshot
   that the script printed and examine it. If the change shows only where the samples do not go, take a screenshot
   there with `tools/Scripts/Screenshot.ps1`.
5. **Get human QA,** for a Big branch (QA size). Medium and Small branches skip this step.
   1. Write a test sheet in the chat, in a numbered list: the command that starts each test, as
      `tools/Scripts/Run.ps1 -Project <project>`, the steps to do, what the user must see, and the edge cases to try.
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
    2. Record the commit of the branch with `git rev-parse <branch>`. The commit of the merge deletes the branch.
    3. Write the commit message to a file that is not in the repository: a subject `<type>: <subject>` for all the
       work of the branch, and its decisions in the body.
    4. Run `git -C <main checkout> merge --squash <branch>`, then `git -C <main checkout> commit -F <file>`, each in
       a command of its own, one time.
    5. If the app refuses the two commands, give them to the user, each in a block of its own. Then stop until the
       user says that they ran. The app can refuse a git command that names a different checkout, and no setting
       changes that. Do not change the main checkout's branch in a different way. Do not give the merge to a
       different session, unless the user tells you to.
    6. Make sure that `git diff <main checkout's branch> <the commit that you recorded>` prints nothing. If it prints
       a difference, stop and tell the user. If not, and `git branch` still lists the branch, run
       `git branch -D <branch>`.
    7. Read the "work left behind" list that the commit printed (Worktrees). Remove each worktree that you made and
       whose work is in `dev`. Ask the user about the rest in one question. Do not delete a worktree or a branch
       that has work outside `dev` or changes that are not committed.
11. **Propose the next slice or effort** in one line, and stop. Do not start it.
