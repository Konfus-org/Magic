# Contributing

Follow the [Code of Conduct](CODE_OF_CONDUCT.md) in every space of the project.

## Make a change

1. Read the [README](../README.md) for the requirements and the build.
2. Once for each clone, set up the git hooks ([Git hooks](TOOLS.md#git-hooks)).
3. Make a branch from `dev`.
4. Before you change an area, read its doc in `docs/`, such as [Rendering](RENDERING.md) or [Shaders](SHADERS.md).
5. Make the change.
6. If the change alters how an area works, update its doc in the same change.
7. Format the change with `tools/Scripts/Format.ps1`.
8. Run `tools/Scripts/Validate.ps1`. All its steps must pass ([Tools](TOOLS.md)).
9. Open a pull request from your fork into `dev`.

Code follows the [Code Standards](CODE_STANDARDS.md). Tests follow [Tests](TESTS.md). Docs follow the
rules of the [ste-docs skill](../tools/Agents/skills/ste-docs/SKILL.md#rules).

## Pull requests

- Keep a branch short.
- A maintainer reviews the pull request. The maintainer approves it when each comment has an answer.
- The reviewer checks that the change follows the Code Standards, and the rules in
  [Implement](../tools/Agents/skills/slice/SKILL.md#implement) and [Simplest
  First](../tools/Agents/skills/cleanup/SKILL.md#simplest-first).
- The rules of the merge into `main`, and the release that it publishes, are in [CI](CI.md).

## AI-assisted work

AI-assisted contributions follow the same standards. You must understand what you submit, explain it and be ready to
change it. A person reviews and approves each change before it merges. Agents follow [AGENTS.md](../AGENTS.md).
