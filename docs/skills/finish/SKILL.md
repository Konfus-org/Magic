# Finish

The sections that this skill names are in [PROJECT.md](../PROJECT.md). Do not run other checks between the steps.

Use it when the user says "finish": one time for all the slices of the branch. The slow checks run here, and not
in the slices.

1. **Pull.** Commit your work on the branch. Pull the main checkout's branch into it:
   `git merge <main checkout's branch>`. Apply both changes (Branches and Merges).
2. **Clean up.** Do the branch pass of the [cleanup skill](../cleanup/SKILL.md), and commit. Do it for each branch,
   also a small one or a change of docs alone.
3. **Get agent QA,** for a Medium or Big branch (QA size). A Small branch skips this step: run the "Works when" check
   of each of its slices yourself, and fix what fails.
   1. Start the `qa` subagent. Give it the worktree, the main checkout's branch and the brief of
      the slice, or the briefs of the slices of a root branch.
   2. Fix each `REJECT:` line and each `critical` and `high` issue at its cause, and commit. Then get QA again, until
      it gives `VERDICT: PASS`.
   3. Fix the `medium` and `low` issues that are in the branch's scope. Give the others to the user in the summary,
      with the evidence for each one that you do not fix. These fixes need no new QA, unless they add more than about
      100 lines.

   In a swarm, the coordinator does not write code: the cleanup branch pass and each fix are fix slices.
4. **Validate.** Run `tools/Scripts/AgentTaskComplete.ps1`. It picks the level from the diff (Validation).
   - For a `Visual` level, open each screenshot that the script printed and examine it. If the change shows only
     where the samples do not go, take a screenshot there with `tools/Scripts/Screenshot.ps1`.
   - For a `Visual` level, also run the visual tests against the control and get the blind review, as "The finish
     pass" of the [rendering skill](../rendering/SKILL.md) says. A `Code` or `Docs` level runs no visual tests.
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
     not check. For a visual change, what the screenshots show, and the answers of the blind review with what you
     did about each fault.
   - Each type, member, field and parameter that you added, and the caller that needs it. Remove each one that has no
     caller (Simplest First).
   - The next work that you propose, in one line.
7. **Start the user's review.** From the worktree, run `plannotator review --base <main checkout's branch>` in the
   background, and wait for it. If it stops before the user decides, run it again. The comments of the user stay.
8. **Address the comments.** Address all the comments of the round. If you do not address a comment, give the
   evidence. Commit, validate one time for the round, and start again at the summary.
9. **Ask for the merge.** When the user's review closes with an approval or with no comments, ask in the chat: "Is
   `<branch>` complete? Can I merge it into `<main checkout's branch>`?" Stop and wait.
   - Only a yes in the chat approves the merge ([Branches and Merges](../PROJECT.md#branches-and-merges)).
   - If the user asks for more work on the feature, do it. Then start again at the pull.
   - If the yes comes while the user's review is open, stop the review.
10. **Merge,** after the yes:
    1. If the main checkout's branch moved, pull and validate again. Do not get QA again.
    2. In the main checkout, run `git merge --squash <branch>`, then `git commit -m "<type>: <subject>"`, each in a
       command of its own, one time. Write a subject for all the work of the branch, and put its decisions in the
       body.
    3. Make sure that the branch is closed, as "After a merge" in the
       [tidy-worktrees skill](../tidy-worktrees/SKILL.md) says.
11. **Propose the next slice or effort** in one line, and stop. Do not start it.
