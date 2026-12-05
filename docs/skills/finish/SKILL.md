# Finish

The sections that this skill names are in [PROJECT.md](../PROJECT.md). Do not run other checks between the steps.

1. **Pull.** Commit your work on the branch. Pull the main checkout's branch into it:
   `git merge <main checkout's branch>`. Apply both changes (Branches and Merges).
2. **Clean up, then get QA.** Do both for each branch, also a small one or a change of docs alone.
   1. Do the branch pass of the [cleanup skill](../cleanup/SKILL.md), and commit.
   2. Start the `qa` subagent. Give it the worktree, the main checkout's branch and the brief of
      the slice, or the briefs of the slices of a root branch.
   3. Fix each `REJECT:` line and each `critical` and `high` issue at its cause, and commit. Then get QA again, until
      it gives `VERDICT: PASS`.
   4. Fix the `medium` and `low` issues that are in the branch's scope. Give the others to the user in the summary,
      with the evidence for each one that you do not fix. These fixes need no new QA, unless they add more than about
      100 lines.

   In a swarm, the coordinator does not write code: the cleanup branch pass and each fix are fix slices.
3. **Validate.** Run `tools/Scripts/AgentTaskComplete.ps1 -Change <level>` at the level of the branch. For a root
   branch, use the highest level of its slices (Validation).
4. **Look at the pictures.** For a `Visual` change, open each screenshot that the script printed and examine it. If
   the change shows only where the samples do not go, take a screenshot there with `tools/Scripts/Screenshot.ps1`.
   For a change to what the engine draws, also get the blind review of the
   [rendering skill](../rendering/SKILL.md).
5. **Write the summary:**
   - What changed and why. Give the reason for each hunk where it is not clear. Keep the cleanup hunks apart from the
     fix. For a root branch, one line for each slice.
   - The level that you validated at, your assumptions, and what you did not check. For a visual change, what the
     screenshots show, and the answers of the blind review with what you did about each fault.
   - Each type, member, field and parameter that you added, and the caller that needs it. Remove each one that has no
     caller (Simplest First).
   - The next work that you propose, in one line.
6. **Start the user's review.** From the worktree, run `plannotator review --base <main checkout's branch>` in the
   background, and wait for it. If it stops before the user decides, run it again. The comments of the user stay.
7. **Address the comments.** Address all the comments of the round. If you do not address a comment, give the
   evidence. Commit, validate one time for the round, and start again at the summary.
8. **Ask for the merge.** When the user's review closes with an approval or with no comments, ask in the chat: "Is
   `<branch>` complete? Can I merge it into `<main checkout's branch>`?" Stop and wait.
   - Only a yes in the chat approves the merge ([Branches and Merges](../PROJECT.md#branches-and-merges)).
   - If the user asks for more work on the feature, do it. Then start again at the pull.
   - If the yes comes while the user's review is open, stop the review.
9. **Merge,** after the yes:
   1. If the main checkout's branch moved, pull and validate again. Do not get QA again.
   2. In the main checkout, run `git merge --squash <branch>`, then `git commit -m "<type>: <subject>"`, each in a
      command of its own, one time. Write a subject for all the work of the branch, and put its decisions in the
      body.
   3. Make sure that the branch is closed, as "After a merge" in the
      [tidy-worktrees skill](../tidy-worktrees/SKILL.md) says.
10. **Propose the next slice or effort** in one line, and stop. Do not start it.
