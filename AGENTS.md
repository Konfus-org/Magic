# AI Agent Guidelines

How agents work in this repository. The detail of each rule and the index of the scripts are in
[`PROJECT.md`](docs/skills/PROJECT.md): read the sections that the task needs. Use a skill on your own, without being
asked, when its trigger fits: read its `SKILL.md` in [`docs/skills/`](docs/skills) and follow it.

## Always

These rules apply to each task, also when no skill is in use. A name in brackets is the section of PROJECT.md that
has the detail.

- **New work starts with a skill.** A change uses the slice skill, a larger effort the kickoff skill. Understand the
  problem first. Then enter plan mode, ask the questions together, and wait for the user's yes to the plan before the
  first edit.
- **Each request gets the plan,** a Small change too (QA size). A slice of a plan that the user agreed to starts
  with no wait.
- **A decision that is hard to reverse needs the user's yes:** a public API, a file format, a new dependency or gem,
  the architecture (Decisions).
- **Work in a worktree.** Use the one that the app made, or make one before the first edit, also when the task
  started as a question. Never edit or commit in the main checkout. The final merge is the one exception (Worktrees).
- **Name the branch `<type>/<feature>`,** such as `fix/material-cache-leak`. If the app made the branch, rename it
  before the first commit (Worktrees).
- **One merge at the end, on the user's yes.** A branch merges when the whole feature is complete, not when a part
  of it works. Never merge on your own. At the end, after the cleanup branch pass, QA and the stamp, ask
  the user in the chat if the feature is complete and if you can merge, and wait. Only a yes in the chat approves
  the merge: a review with no comments does not. Work that the user adds goes on the same branch (the finish skill,
  Branches and Merges). Push only to `dev`, never to `main`.
- **Fix the cause.** Do not make a test weaker, skip it or delete it, do not suppress a warning, and do not hide a
  fault.
- **Stop and report** when the same fix failed two times, or when the work leaves the brief (When Blocked).
- **Slices are fast, the checks come at the end.** After the plan's yes, each slice gets only the fast check: the
  build, then a commit. Cleanup, QA, the tests, the visual tests and the user's review run one time, when the user
  says "finish". QA runs only for a Medium or Big branch, human QA only for a Big branch, and the visual tests only
  when the script validates at the `Visual` level (Slices, QA size, Validation).
- **Post the status.** Post it in a code block with a progress bar, when a step finishes and at the end of each
  turn that leaves work open (Status).
- **Start Magic only with the scripts** (Commands). Give each command a time limit (the timeouts skill).
- **Never commit on `dev` or `main`.** `dev` takes only the final merge of a branch, and `main` only the merge of
  `dev`. Write `FORCE:` at the start of a subject only when the user tells you to (Branches and Merges).
- **Commits:** the subject is `type: subject`, with no scope or area prefix. No co-author lines, and nothing in code,
  comments, commit messages or branch names that hints the work was generated (Commits).
- **Do not write new tests** unless the user asks ([Tests](docs/TESTS.md)).

## Before You Edit

| Document | Read |
| --- | --- |
| [README](README.md) | When you do not know what Magic is, or where a thing is |
| [Code Standards](docs/CODE_STANDARDS.md) | Before editing any `.cs` file: "How we write code" and "Ground rules", then each other section the change needs. Naming, API shape and Performance hold those rules |
| [Shader Standards](docs/SHADER_STANDARDS.md) | Before editing any `.slang` file, or a C# struct that a shader shares |
| [Tests](docs/TESTS.md) | Before running or touching tests |
| [Tools](docs/TOOLS.md) | "Traps" one time, and the section of a script before you run it the first time |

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
- Give the reason for a decision in short sentences in the active voice. The other rules can relax there.
- Do not repeat what the user can see, such as tool output or a file that you sent.
- Do not list the libraries, patterns or internal types that a thing uses.
- End with one question or one next step, if there is one. Do not end with a list of offers.

Use the words in the glossary only with their meanings there.

### Glossary

| Term | Meaning |
| --- | --- |
| slice | One task: its own branch and worktree, or its commits on the root branch of an effort (the slice skill). |
| effort | Work of more than one slice for one goal, on one root branch (the kickoff skill). |
| brief | The short statement of a slice: its goal, mode, scope, check and QA size. |
| main checkout | The first checkout of the repository. Agents do not edit in it. |
| worktree | The git worktree that one branch is built in: the one that the app made, or one under `Magic-worktrees/`. |
| merge target | The branch that a branch merges into: its root branch for a slice of an effort, otherwise the branch of the main checkout. |
| stamp | The record that `tools/Scripts/AgentTaskComplete.ps1` validated an exact state. |
| the user's review | The check of a slice by the user, in plannotator or in the chat. |
| QA | The check of a branch before it merges: it ranks bugs, rejects hacks and fixes nothing (the qa skill). |
| human QA | The user's test of a Big branch, from the test sheet that the agent writes (the finish skill). |
| QA size | Small, Medium or Big: which QA a branch gets (PROJECT.md, QA size). |
| root branch | The one branch of an effort. Its slices go into it, and it merges into the main checkout's branch one time, at the end. |
| gem | A plugin: a part of the engine that a project adds or replaces. |
| hook | A method that the engine calls on a gem each frame (Code Standards). |
| agent hook | A check that Claude Code runs on its own (`.claude/settings.json`, PROJECT.md "Agent hooks"). |
| git hook | A check that git runs on a commit (`.githooks/`). |
