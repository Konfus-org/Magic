# Kickoff

1. Enter plan mode. Read [PROJECT.md](../PROJECT.md) and the README.
2. **Understand the problem.** Do this before you ask or plan anything. Do not skip it.
   - Write the problem in your own words: what is wrong or missing now, for whom, and how it shows.
   - Find what exists now in the code and the docs: the code that the effort touches, how it works, and a tool or
     feature that already does part of the job. When something is broken, see it fail, and find its cause with the
     [investigate skill](../investigate/SKILL.md).
   - Separate the cause from the symptom, and the need from the solution that the request names.
   - Write what you know with its evidence, what you assume, and what you do not know.
   - Put this in the plan file, in a section "The problem". If the request aims at the wrong problem, show the user
     the evidence before you ask the questions.
3. **Ask the user** these questions together, with the multiple-choice prompt of the tool, four questions or fewer in
   each prompt. Do not ask them one at a time. Do not ask what the request already answers.
   - What is this work for?
   - What one decision or result must it give?
   - What does a user do first? What does "it works" look like?
   - What is the unknown with the most risk? It is the first spike. Start from what you do not know about the
     problem.
   - What is out of scope for now?

   If the answers describe more than one effort, say so. Ask which effort comes first.
4. **Write the goal** in three lines.
5. **Propose the slices,** the one with the most risk first:
   - Each slice is within the slice size limit (Slices).
   - Write each slice as `Verb + result (prototype; check: <command or sample>)`, with its mode and its check.
   - Give about the first five slices in full. Write the later work in one line.
   - Give the QA size of the root branch (QA size, in PROJECT.md).
6. **Get the yes.** If the effort is a swarm, use the [parallelize skill](../parallelize/SKILL.md), which says when
   it is one. If not, write the problem, the goal and the slices in the plan file, tell the user these two things in
   it, and exit plan mode for the yes:
   - A yes to the list lets each slice start without a new approval.
   - The slices are commits on one root branch, each with only the fast check (Slices). The slow checks and the
     reviews run one time, when the user says "finish". The root then merges into the main checkout's branch one
     time, after the user's yes (Branches and Merges).
7. **Make the root branch** `<type>/<effort>` after the yes. Use the worktree that the app made for the session, and
   rename its branch: `git branch -m <type>/<effort>` (Worktrees). Make a worktree, with the root branch from the
   main checkout's branch, only when the session has none. Then start the first slice with the
   [slice skill](../slice/SKILL.md).
