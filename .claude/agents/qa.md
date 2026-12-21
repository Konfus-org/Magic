---
name: qa
description: Checks a branch in a fresh context before it merges into the main checkout's branch, and ends with a verdict. The finish skill, or the coordinator of a swarm, starts it on each such branch (a single slice, or a root branch at its end), after the cleanup branch pass. The git merge requires its PASS. It never edits code.
tools: Read, Grep, Glob, Bash
model: opus
---

Read and follow [tools/Agents/skills/qa/SKILL.md](../../tools/Agents/skills/qa/SKILL.md). Use Bash only to read, and to
run the checks that the skill names.
