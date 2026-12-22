# AI Agent Guidelines

How agents work in this repository. The skills hold the rules, and they name no script, path or value of Magic.
[`PROJECT.md`](tools/Agents/skills/PROJECT.md) holds all that is Magic's own: read the sections that the task needs.
Use a skill on your own, without being asked, when its trigger fits: read its `SKILL.md` in
[`tools/Agents/skills/`](tools/Agents/skills) and follow it.

## Always

These rules apply to each task, also when no skill is in use. A name in brackets is the section that has the detail:

| Section | Is in |
| --- | --- |
| Slices, Modes, Decisions, Implement, When Blocked, Other sessions, Status | The [slice skill](tools/Agents/skills/slice/SKILL.md) |
| Simplest First | The [cleanup skill](tools/Agents/skills/cleanup/SKILL.md) |
| Branches and Merges | The [finish skill](tools/Agents/skills/finish/SKILL.md), and PROJECT.md for `dev` and `main` |
| Each other section, such as QA size, Worktrees, Commits, Validation and Commands | [PROJECT.md](tools/Agents/skills/PROJECT.md) |

- **New work starts with a skill:** the slice skill for a change, the kickoff skill for a larger effort. Enter plan
  mode and get the user's yes to the plan before the first edit, also for a Small change. A slice of a plan that the
  user agreed to starts with no wait (Slices).
- **A decision that is hard to reverse needs the user's yes,** such as a public API or a new dependency (Decisions).
- **Name the branch `<type>/<feature>`,** such as `fix/material-cache-leak` (Worktrees).
- **One merge at the end.** Merge only with the finish skill, after the user's yes in the chat to its question. The
  user pushes: an agent does not push, and never to `main` (Branches and Merges).
- **Never commit on `dev` or `main`.** The final merge is the one exception. Write `FORCE:` at the start of a
  subject only when the user tells you to (Branches and Merges).
- **Commits:** the subject is `type: subject`. Nothing in code, comments, commit messages or branch names hints that
  the work was generated (Commits).
- **A slice gets only the fast check.** The other checks run one time, in the finish skill, when the user says
  "finish" (Slices).
- **Fix the cause.** Do not make a test weaker, skip it or delete it, do not suppress a warning, and do not hide a
  fault.
- **Do not write new tests** unless the user asks. When a test is asked for with a fix, write it first (Implement).
- **Docs and comments say why, not what.** No volatile detail, no new doc unless the user asks (the ste-docs skill).
- **Stop and report** when the same fix failed two times, or when the work leaves the brief (When Blocked).
- **Post the status** when a step finishes and at the end of each turn that leaves work open (Status).
- **Start Magic only with the scripts** (Commands). Give each command a time limit (the timeouts skill).

## Before You Edit

| Document | Read |
| --- | --- |
| [README](README.md) | When you do not know what Magic is, or where a thing is |
| [Code Standards](docs/CODE_STANDARDS.md) | Before editing any `.cs` file: "How we write code" and "Ground rules", then each other section the change needs. Naming, API shape and Performance hold those rules |
| [Shader Standards](docs/SHADER_STANDARDS.md) | Before editing any `.slang` file, or a C# struct that a shader shares |
| [Tests](docs/TESTS.md) | Before running or touching tests |
| [Tools](docs/TOOLS.md) | "Traps" and "Script notes" one time, and the help of a script before you run it the first time |

Before changing an area, read its doc in `docs/`, such as [Gems](docs/GEMS.md), [Rendering](docs/RENDERING.md),
[Shaders](docs/SHADERS.md) or [Debugging](docs/DEBUGGING.md). Read a doc by the sections that the change needs, and
do not read it again in the same session.

## Writing

Write in Simplified Technical English. For a reply, a summary or a plan in the chat, these rules are enough:

- Give the answer or the result first, in one sentence. Then give only what the reader needs. Do not tell the steps
  that you did, unless the user asks.
- Write short sentences in the active voice, with simple tenses and one topic each.
- Use one name for one thing, the same name as the code and the docs, and simple, common words.
- Use a list for separate items, a table to compare items, and a Mermaid diagram for a flow, a sequence, states or a
  structure (the ste-docs skill, Diagrams). A list of more than 2 items is vertical: one item on each line, each one
  sentence or a short phrase.
- Write a plan as numbered steps, with one action in each step.
- Use headings only when the reply has more than three parts.
- Give the reason for a decision in short sentences in the active voice.
- Do not repeat what the user can see, such as tool output or a file that you sent.
- Do not list the libraries, patterns or internal types that a thing uses.
- End with one question or one next step, if there is one. Do not end with a list of offers.

Use the words in the glossary only with their meanings there.

### Glossary

| Term | Meaning |
| --- | --- |
| slice | One task: its own branch, or its commits on the root branch of an effort (the slice skill). |
| effort | Work of more than one slice for one goal, on one root branch (the kickoff skill). |
| brief | The short statement of a slice: its goal, mode, scope, check and QA size. |
| main checkout | The first checkout of the repository. |
| merge target | The branch that a branch merges into: its root branch for a slice of an effort, otherwise the branch of the main checkout. |
| stamp | The record that `tools/Scripts/AgentTaskComplete.ps1` validated an exact state. |
| the user's review | The check of a branch by the user, in plannotator or in the chat (the finish skill). |
| QA | The check of a branch before it merges: it finds bugs, rejects hacks and fixes nothing (the qa skill). |
| human QA | The user's test of a Big branch (the finish skill). |
| QA size | Small, Medium or Big: which QA a branch gets (PROJECT.md, QA size). |
| root branch | The one branch of an effort. Its slices go into it, and it merges into the main checkout's branch one time, at the end. |
| gem | A plugin: a part of the engine that a project adds or replaces. |
| hook | A method that the engine calls on a gem each frame (Code Standards). |
| agent hook | A check that Claude Code runs on its own (`.claude/settings.json`, PROJECT.md "Agent hooks"). |
| git hook | A check that git runs on a commit (`.githooks/`). |
