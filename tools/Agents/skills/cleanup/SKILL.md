# Cleanup

A cleanup makes code smaller, simpler and clearer. It does not change what the code does. The sections that this
skill names are in [PROJECT.md](../PROJECT.md).

| Use | When | Edits |
| --- | --- | --- |
| Branch pass | The finish skill, before QA, on each branch | Yes, without a plan |
| Target | The user names code to clean up | Yes, after the user approves the plan |
| Area review | The user asks to simplify or review an area, or the target is too big for one slice | No. It writes a review |

## The changes

Look for these changes, in this order. For each part, ask: "Is there a more elegant version?"

1. Remove what Simplest First forbids, and code that nothing calls.
2. Merge what repeats. Use a method, type or library feature that exists in place of new code.
3. Put a method with one caller back into its caller, as a section with a short comment. When you put a method into
   a constructor, build the result.
4. Find a better data shape or a different frame that removes the special cases.
5. Make deep nesting flat with guard clauses and early returns.
6. Use the API shape that fits each call site ([API shape](../../../../docs/CODE_STANDARDS.md#api-shape)).
7. Make the names and the folders say what each thing is and does ([Naming](../../../../docs/CODE_STANDARDS.md#naming)).
   Each thing is where a reader looks for it first.
8. Fix what breaks a best practice of the language or its framework. Use a current language or library feature where
   it makes the code simpler.

Check each change against the code before you make or write it: what calls it, and what can break.

## Branch pass

1. Read `git diff <merge target>...<branch>`. The scope is the lines that the branch adds or changes, the members
   that it changes, and what they call directly. For a `prototype` slice, the scope is only the lines that the slice
   writes. A `spike` gets no pass.
2. Make the changes above in that scope. Also clean these:
   - A misleading name, a stale comment, and a comment that restates its line.
   - A block with no comment whose purpose is not obvious.
   - A dead private or internal member, a `!`, a duplicate, and a nested `if` that a guard clause makes flat.
   - A docstring that the branch made wrong.
   - What the branch made unnecessary, and each member that it added without a caller.
3. Stop when a cleanup grows past a few lines, reaches a file that the branch does not touch, or needs a decision.
   It is not part of the pass. Write it in the summary as a proposed follow-up.
4. Run the fast check (Slices).

## Target

1. **Find the target.** Name the files and members that the user means. If the target is too big for one slice, do
   an area review first. Then do each of its slices as a target.
2. **Read before you change.** Read the target and its callers. Write down what the target does now, and the check
   that shows it.
3. **Find the changes** above.
4. **Write the cleanup plan** as "Agree on a plan" in the [slice skill](../slice/SKILL.md) says. The plan has:
   - Each change in one line, with its reason.
   - Code before and after each important change, short enough to read quickly.
   - When the change moves types, layers or calls: a Mermaid diagram of the architecture before and after
     (Diagrams, in the [ste-docs skill](../ste-docs/SKILL.md)).
   - An estimate of the lines that it removes.
   - The decisions that need the user's yes (Decisions), and each removal of a feature that a user can see.
   - If the target is `spike` or `prototype` code that nothing depends on yet, a note that says so (Modes).
5. **Do the plan, and keep the behavior the same.**
   - Run the fast check (Slices).
   - Run the check that you wrote down before and after the change.
6. **Report:**
   - The net change in lines, as measured.
   - What you removed, merged, made flat and renamed, one line each.
   - If the architecture changed, the Mermaid diagram of the architecture after the change.
   - Each change in behavior that the user approved.
   - What you saw but did not change, and why: too big, out of scope, or a decision for the user.

## Area review

1. **Select one area** with the user: a gem, or a folder of Core. A larger request is more than one review.
2. **Read what you judge the area against:** Simplest First, the [Code Standards](../../../../docs/CODE_STANDARDS.md),
   the root README and the doc in `docs/` for the area. Then read each file in the area, and how the rest of the code
   calls it.
3. **Find the changes** above.
4. **Write the review** to `Build/Reviews/<Area>-<yyyy-MM-dd>.md`. Git does not track that folder. The review has
   these parts:
   1. **How to use it:** do one slice at a time. Read the index and the findings of that slice, not the whole file.
      Check each finding against the code first. Keep the behavior the same.
   2. **Decisions for the owner:** each finding that needs the user's yes (Decisions), or deletes something that a
      user can see. Mark each one as "needs approval".
   3. **The slice plan:** the findings in slices within the slice size limit (Slices), grouped by the files that
      they touch. Give each slice its branch, its net lines and its QA size.
   4. **The index** of the findings.
   5. **Each finding** as `### <AREA>-<n>: <title>`, with its `file:line` and what is wrong, the simpler version in a
      few lines, the lines that it removes and its risk, and, when it moves types, layers or calls, a Mermaid diagram
      of the architecture before and after.
5. **Give it to the user:** the total lines that it removes, and the decisions that wait for the owner. Offer to run
   the slices that need no decision, each as a target.
