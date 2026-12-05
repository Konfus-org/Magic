# SessionStart: puts the checkout and its merge target in Claude's context, so the workflow starts without a command.
. (Join-Path $PSScriptRoot 'common.ps1')
try {
    $hook = Read-HookInput
    $cwd = [string](Get-Field $hook 'cwd')
    if (-not $cwd) { $cwd = $env:CLAUDE_PROJECT_DIR }
    $checkout = Get-Checkout $cwd
    if (-not $checkout) { exit 0 }
    # The git hooks run only when the clone names their folder, so a new clone gets it at its first session.
    if (-not (Invoke-Git $checkout.Top @('config', 'core.hooksPath'))) {
        Invoke-Git $checkout.Top @('config', 'core.hooksPath', '.githooks') | Out-Null
    }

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
