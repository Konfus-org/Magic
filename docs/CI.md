# Continuous integration

GitHub runs the workflows in `.github/workflows/` on each pull request into `dev` or `main`, and on each push to
these branches.

## Checks

| Check | What it does |
| --- | --- |
| Build | Runs the Build and Headless steps of `tools/Scripts/Validate.ps1` in `Release`, on Windows, Linux and macOS ([Tools](TOOLS.md#validateps1)) |
| Test | Runs the Test step on Linux |
| Commits | Makes sure that the subject of each commit starts with `type: ` ([Commits](../tools/Agents/skills/PROJECT.md#commits)) |
| Docs | Makes sure that each link in the Markdown files resolves |
| CodeQL | Runs the CodeQL analysis of GitHub on the C# code |
| Source is dev | Fails a pull request into `main` that does not come from `dev` |

The Screenshot step does not run in CI.

## The merge into `main`

Two rulesets on GitHub apply these rules:

- `main` changes only through a pull request from `dev`, which merges with a merge commit.
- All the builds and all the tests must pass before the merge: the ruleset of `main` requires the Build, Test and
  Source is dev checks. `dev` needs no passing check.
- GitHub refuses a force push to `dev` or `main`, and their deletion.
- A repository admin can bypass both rulesets.

The ruleset of `main` names its checks by the names of the jobs. Give each job a name that no other job has. To
change a ruleset, see [Git hooks](TOOLS.md#git-hooks).

## Native libraries

CI keeps the built native libraries in a cache. If a cold build of them gets near its time limit, use a larger
runner. Do not make the limit longer.

## Releases

When all the builds of a push to `main` pass, their packages become a GitHub release with the tag `v<version>`. The
version is the `VersionPrefix` of Magic, with the run number as the patch. `cliff.toml` sets the groups of the release
notes.
