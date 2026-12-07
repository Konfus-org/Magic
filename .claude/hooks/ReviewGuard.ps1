# The second check of the merge guard: a git merge in the main checkout needs the qa subagent's last verdict on the
# merged branch to be PASS, unless the branch is Small (docs/skills/PROJECT.md, QA size).
# tools/Scripts/AgentTaskComplete.ps1 -Hook finds the main checkout and the branch in the command, checks the stamp and
# then runs this script in the same process
# (docs/skills/PROJECT.md, Branches and Merges).
# Exits 2 with the reason on stderr to refuse, which the agent is shown.
param(
    [Parameter(Mandatory)] [string] $Top,
    [Parameter(Mandatory)] [string] $Branch
)
. (Join-Path $PSScriptRoot 'common.ps1')

try {
    $checkout = Get-Checkout $Top
    if (-not $checkout -or -not (Test-ThisRepository $checkout) -or $checkout.IsWorktree) { exit 0 }
    $branch = $Branch
    if (-not (Invoke-Git $checkout.Top @('rev-parse', '--verify', '--quiet', "refs/heads/$branch"))) { exit 0 }

    if ($checkout.Target -and (Test-SmallBranch $checkout.Top $branch $checkout.Target)) { exit 0 }

    # The stamp counts only when QA checked a commit of this branch: an old stamp of a branch with the same name does not.
    $stamp = Get-ReviewStamp $checkout $branch
    $lines = @(if (Test-Path -LiteralPath $stamp) { Get-Content -LiteralPath $stamp })
    $checked = if ($lines.Count -gt 0) { $lines[0].Trim([char]0xFEFF, ' ') } else { '' }
    $common = if ($checked) { [string](Invoke-Git $checkout.Top @('merge-base', $checked, $branch)) } else { '' }
    if (-not $checked -or $common -ne $checked) {
        [Console]::Error.WriteLine("$branch has no QA: do the cleanup branch pass, then run the qa subagent in its worktree (the finish skill, 'Get agent QA').")
        exit 2
    }
    if ((Get-Verdict ($lines -join "`n")) -ne 'PASS') {
        [Console]::Error.WriteLine("QA of $branch did not pass: fix each REJECT and each critical and high issue at its cause, then run the qa subagent again (the finish skill, 'Get agent QA').")
        exit 2
    }
    exit 0
} catch {
    exit 0
}
exit 0
