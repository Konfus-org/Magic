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
        $out.Add("- Main checkout, on $($checkout.Target). Edits here are refused: start the session with a worktree (docs/skills/PROJECT.md, Worktrees).")
    }

    # The desktop app names the branch of a new session before the agent's first turn, so the agent must rename it.
    $branch = [string](Invoke-Git $checkout.Top @('symbolic-ref', '--short', '-q', 'HEAD'))
    if ($checkout.IsWorktree -and $branch -and -not (Test-BranchName $branch)) {
        $out.Insert(2, "- Rename the branch: '$branch' is not of the form <type>/<feature>, such as fix/material-cache-leak. When the brief is agreed, run git branch -m <type>/<feature>. A commit on this branch is refused (docs/skills/PROJECT.md, Worktrees).")
    }
    [Console]::Out.Write(($out -join "`n"))
} catch {
    exit 0
}
exit 0
