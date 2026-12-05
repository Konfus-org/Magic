# Tidy worktrees

A branch closes when its work is in `dev`. This is a hard rule. No merged branch stays, also not the branch of the
session that merged it. `dev` stays when it merges into `main`.

> **Warning:** Do not remove a worktree or a branch that has work that is not also somewhere else. Leave abandoned
> work where it is.

## The check

The work of a branch is in its merge target when `git merge-tree --write-tree <merge target> <branch>` prints the
same tree as `git rev-parse "<merge target>^{tree}"`.

The final merge makes one commit of a branch. Thus `git branch --merged` does not list the branch, and
`git branch -d` refuses it. Use `git branch -D`, only after the check passed for that branch.

## After a merge

The commit of the final merge removes the worktree and deletes the branch ([Git hooks](../../TOOLS.md#git-hooks)).
A worktree that the app made, in `.claude/worktrees`, stays on a detached HEAD with no branch. The app removes it
with its session.

1. Run `git branch` and `git worktree list`.
2. If the branch is there, do the check. Then run `git worktree remove` and `git branch -D`. In a worktree that the
   app made, run `git checkout --detach`, not `git worktree remove`.
3. Remove each other worktree and branch that you made for the task in the same way.
4. Delete the side sessions that you started and that are done (Sessions).

## Tidy

1. Run `git worktree list` and `git branch`. Look at the sessions of the repository.
2. Remove each worktree and branch for which these two conditions are true:
   - Its session is gone.
   - Its work is in the merge target (The check), or all its commits are in a remote branch.

   Run `git worktree remove`, then `git branch -D`. In a worktree that the app made, run `git checkout --detach`,
   not `git worktree remove`.
3. Delete each session that is done (Sessions).
4. Report the rest in a few lines.

## Sessions

A session is done when these three conditions are true:

- It does not run.
- Its work merged, or its question has an answer.
- Nothing in it waits for the user.

Keep a session that was interrupted, that never started, or that waits for the user.

- Delete only the side sessions that you started. The user must approve each delete. A coordinator closes its own
  workers without a new approval ([parallelize skill](../parallelize/SKILL.md)).
- Before you delete a session, detach each side session that it started and that still runs. Or wait until they
  stop.
- After you delete a session, remove its worktree and branch as Tidy says.
