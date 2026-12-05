# SessionStart: puts the checkout and its merge target in Claude's context, so the workflow starts without a command.
. (Join-Path $PSScriptRoot 'common.ps1')
try {
    $hook = Read-HookInput
    $cwd = [string](Get-Field $hook 'cwd')
    if (-not $cwd) { $cwd = $env:CLAUDE_PROJECT_DIR }
    $checkout = Get-Checkout $cwd
    if (-not $checkout) { exit 0 }

    $out = New-Object System.Collections.Generic.List[string]
    $out.Add('Magic workflow state, from the SessionStart hook:')
    if ($checkout.IsWorktree) {
        $out.Add("- Worktree: $($checkout.Top). Merge target: $($checkout.Target).")
    } else {
        $out.Add("- Main checkout, on $($checkout.Target). Edits here are refused: make a worktree before the first edit (docs/skills/PROJECT.md, Worktrees).")
    }
    # Ask for a tidy only when there is something to tidy: a worktree whose folder is gone, or one whose branch merged
    # into the merge target and that has no change that is not committed.
    $finished = 0
    if ($checkout.Target) {
        $path = $null
        foreach ($line in @(Invoke-Git $checkout.Top @('worktree', 'list', '--porcelain'))) {
            if ($line -like 'worktree *') { $path = $line.Substring(9) }
            if ($line -match '^branch refs/heads/(.+)$' -and $Matches[1] -ne $checkout.Target -and
                (ConvertTo-Key $path) -ne (ConvertTo-Key $checkout.Top)) {
                $gone = -not (Test-Path -LiteralPath $path)
                if ($gone -or (Test-BranchMerged $path $Matches[1] $checkout.Target)) { $finished++ }
            }
        }
    }
    $out.Add('- A request starts when the user agrees to its brief and plan; a small change, or a slice of an agreed plan, starts after its brief (the slice skill). A new effort too big for one slice starts with the kickoff skill. A swarm runs only when the user asks for one, or at four or more slices that do not depend on each other (the parallelize skill).')
    $out.Add('- Hard rule: an effort of more than one slice has one root branch; its slices go into it, and it merges into the main checkout''s branch one time, at the end, after the user''s yes (docs/skills/PROJECT.md, Branches and Merges).')
    $out.Add('- A git merge in the main checkout needs AgentTaskComplete and a QA PASS from the qa subagent first, for each branch, after the cleanup branch pass. Commits are free.')

    # The desktop app names the branch of a new session before the agent's first turn, so the agent must rename it.
    $branch = [string](Invoke-Git $checkout.Top @('symbolic-ref', '--short', '-q', 'HEAD'))
    if ($checkout.IsWorktree -and $branch -and -not (Test-BranchName $branch)) {
        $out.Insert(2, "- Rename the branch: '$branch' is not of the form <type>/<feature>, such as fix/material-cache-leak. When the brief is agreed, run git branch -m <type>/<feature>. A commit on this branch is refused (docs/skills/PROJECT.md, Worktrees).")
    }
    if ($finished -gt 0) {
        $out.Insert(2, "- Tidy first: $finished finished worktree(s) (the tidy-worktrees skill).")
    }
    [Console]::Out.Write(($out -join "`n"))
} catch {
    exit 0
}
exit 0
