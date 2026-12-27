<#
.SYNOPSIS
Takes, waits for or releases a profiling turn: the time in which one worktree alone builds and runs Magic, so that its
profile or measurement of CPU, RAM or GPU use is not disturbed.

.DESCRIPTION
A turn is a small file in the repository's git folder, which every worktree shares: the worktree that holds it, its
branch and the time that it ends. -Minutes takes the turn for the worktree that the script is in. It first waits, up to
ten minutes, until no run of Magic, build or test run from another worktree is going, and the minutes start after
that. It fails when another worktree holds a turn that has not ended, or when the other runs don't end in time.
-Release ends the worktree's turn: run the copy of the script in the worktree that holds it. -Wait waits while another
worktree holds a turn, and returns at once otherwise: the scripts that run Magic or the tests call it before each
step. -Build runs a build or a format: on Windows at once, at idle priority, which every process it starts takes too,
so that it uses only what the profiled run leaves idle; elsewhere after -Wait. A turn ends by itself at its time, so a
holder that stops can't block the others. -Slot waits for a free run slot and returns it, open: the scripts that run
Magic or the tests hold one while they run, so that the sessions can build at the same time but run only a few at a
time (the environment variable MAGIC_RUN_SLOTS, 1 if not set). A slot is a file in the git folder that its holder keeps
open; the holder disposes it when done, and the system frees it when the holder's process ends. MAGIC_RUN_SLOTS takes
a whole number of 1 or more, and the wait for a slot gives up after 24 hours with the holders named. Runs from any
current directory.

.PARAMETER Minutes
Takes the turn for this many minutes, at most 20.

.PARAMETER Release
Ends this worktree's turn.

.PARAMETER Wait
Waits while another worktree holds a turn.

.PARAMETER Slot
Waits for a free run slot and returns it. Dispose it when the run ends.

.PARAMETER Build
The build or format to run without disturbing another worktree's turn. The script exits with its exit code.

.EXAMPLE
tools/Scripts/Profiling.ps1 -Minutes 15

.EXAMPLE
tools/Scripts/Profiling.ps1 -Release
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 20)]
    [int] $Minutes,
    [switch] $Release,
    [switch] $Wait,
    [switch] $Slot,
    [scriptblock] $Build
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# A native command's exit code is read below, never thrown (PowerShell 7.4 would otherwise throw on it).
$PSNativeCommandUseErrorActionPreference = $false

# The build runs here, before this script names anything, as it reads the variables of the script that called this one.
if ($Build) {
    # A native command's stderr is output here, since Windows PowerShell would otherwise stop on its first line.
    $ErrorActionPreference = 'Continue'
    if ([System.Environment]::OSVersion.Platform -eq 'Win32NT') {
        $self = [System.Diagnostics.Process]::GetCurrentProcess()
        $was = $self.PriorityClass
        $self.PriorityClass = 'Idle'
        try {
            & $Build
        } finally {
            $self.PriorityClass = $was
        }
    } else {
        & $PSCommandPath -Wait
        & $Build
    }
    exit $LASTEXITCODE
}

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$common = [string](git -C $root rev-parse --path-format=absolute --git-common-dir)
$branch = [string](git -C $root branch --show-current)
$turn = Join-Path $common 'agent-profiling'

# A path as the turn file and the checks keep it: full, with / between folders, lower case, no / at the end.
function ConvertTo-Key([string] $Path) {
    return [System.IO.Path]::GetFullPath($Path).Replace('\', '/').TrimEnd('/').ToLowerInvariant()
}
$own = ConvertTo-Key $root

# The turn that has not ended yet: its holder's worktree, its branch and the time it ends, in Unix seconds. Nothing
# when there is none. A file that a release deletes while it is read counts as none.
function Get-Turn {
    try {
        $lines = [System.IO.File]::ReadAllLines($turn)
    } catch [System.IO.IOException] {
        return $null
    }
    $holder = ''
    $name = ''
    $until = 0
    foreach ($line in $lines) {
        if ($line -match '^holder:\s*(.+)$') { $holder = $Matches[1].Trim() }
        if ($line -match '^branch:\s*(.*)$') { $name = $Matches[1].Trim() }
        if ($line -match '^until:\s*(\d+)') { $until = [long]$Matches[1] }
    }
    if (-not $holder -or $until -le [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()) { return $null }

    return [pscustomobject]@{ Holder = $holder; Branch = $name; Until = $until }
}

function Format-Time([long] $Seconds) {
    return [DateTimeOffset]::FromUnixTimeSeconds($Seconds).LocalDateTime.ToString('HH:mm')
}

# The runs of Magic, builds and test runs whose program or command line is in another worktree of the repository.
function Get-OtherRuns {
    $others = @(git -C $root worktree list --porcelain | Where-Object { $_ -like 'worktree *' } |
            ForEach-Object { (ConvertTo-Key $_.Substring(9)) + '/' } | Where-Object { $_ -ne "$own/" })
    if ($others.Count -eq 0) { return @() }
    $names = @('Magic', 'dotnet', 'MSBuild', 'testhost')
    if ([System.Environment]::OSVersion.Platform -eq 'Win32NT') {
        $processes = @(Get-CimInstance Win32_Process |
                Where-Object { $names -contains [System.IO.Path]::GetFileNameWithoutExtension($_.Name) } |
                ForEach-Object {
                    [pscustomobject]@{ Id = $_.ProcessId; Text = "$($_.ExecutablePath) $($_.CommandLine)" }
                })
    } else {
        $processes = @(Get-Process -Name $names -ErrorAction SilentlyContinue |
                ForEach-Object { [pscustomobject]@{ Id = $_.Id; Text = "$($_.Path) $($_.CommandLine)" } })
    }
    $runs = @()
    foreach ($process in $processes) {
        $text = $process.Text.Replace('\', '/').ToLowerInvariant()
        foreach ($other in $others) {
            if ($text.Contains($other)) {
                $runs += "$($process.Text.Trim()) (process $($process.Id))"
                break
            }
        }
    }

    return $runs
}

# What holds each slot, read from the slot files, for the message of a wait that gave up.
function Get-SlotHolders([string] $Folder, [int] $Count) {
    return @(1..$Count | ForEach-Object {
        $path = Join-Path $Folder "slot-$_"
        try {
            $stream = [System.IO.File]::Open($path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read,
                [System.IO.FileShare]::ReadWrite)
            try {
                $text = [System.IO.StreamReader]::new($stream).ReadToEnd()
            } finally {
                $stream.Dispose()
            }
            "slot ${_}: " + ((@($text -split "`n") | ForEach-Object { $_.Trim() } |
                Where-Object { $_ }) -join ', ')
        } catch [System.IO.IOException] {
            "slot ${_}: no holder is named"
        }
    })
}

if ($Slot) {
    $slots = Join-Path $common 'agent-runs'
    New-Item -ItemType Directory -Force -Path $slots | Out-Null
    # A full visual-test run holds a slot for hours, so the wait gives up only after a day, and then names the holders.
    $limit = [TimeSpan]::FromHours(24)
    $started = [DateTime]::UtcNow
    $count = 1
    if ($env:MAGIC_RUN_SLOTS -and -not ([int]::TryParse($env:MAGIC_RUN_SLOTS, [ref] $count) -and $count -ge 1)) {
        throw "MAGIC_RUN_SLOTS is '$env:MAGIC_RUN_SLOTS': it takes a whole number of runs of 1 or more."
    }
    $shown = $false
    while ($true) {
        for ($i = 1; $i -le $count; $i++) {
            try {
                $file = [System.IO.File]::Open((Join-Path $slots "slot-$i"), [System.IO.FileMode]::OpenOrCreate,
                    [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::Read)
            } catch [System.IO.IOException] {
                continue
            }
            # Who holds it, for a person who looks.
            $file.SetLength(0)
            $bytes = [System.Text.Encoding]::UTF8.GetBytes("branch: $branch`nprocess: $PID`n")
            $file.Write($bytes, 0, $bytes.Length)
            $file.Flush()
            Write-Output $file
            exit 0
        }
        if (-not $shown) {
            Write-Host "Waiting for a free run slot: $count run(s) of Magic or the tests from other sessions are going (MAGIC_RUN_SLOTS)."
            $shown = $true
        }
        if (([DateTime]::UtcNow - $started) -gt $limit) {
            throw ("No run slot became free in $($limit.TotalHours) hours. " +
                ((Get-SlotHolders $slots $count) -join '; '))
        }
        Start-Sleep -Seconds 5
    }
}

if ($Wait) {
    $shown = $false
    $current = Get-Turn
    while ($null -ne $current -and $current.Holder -ne $own) {
        if (-not $shown) {
            $ends = Format-Time $current.Until
            Write-Host "Waiting for the profiling turn of $($current.Branch), which ends at $ends."
            $shown = $true
        }
        Start-Sleep -Seconds 5
        $current = Get-Turn
    }
    exit 0
}

if ($Release) {
    try {
        if ([System.IO.File]::ReadAllText($turn) -match "(?m)^holder:\s*$([regex]::Escape($own))\s*$") {
            Remove-Item -LiteralPath $turn
        }
    } catch [System.IO.IOException] {
        # There is no turn to release.
    }
    exit 0
}

if (-not $PSBoundParameters.ContainsKey('Minutes')) {
    Write-Host 'Take a turn with -Minutes, or use -Release, -Wait or -Build.'
    exit 1
}

# Take the turn: refuse a turn that another worktree holds, clear an ended one, and create the file only if no other
# take created it first.
$current = Get-Turn
if ($null -ne $current -and $current.Holder -ne $own) {
    Write-Host "$($current.Branch) holds the profiling turn until $(Format-Time $current.Until)."
    exit 1
}
$deadline = [DateTimeOffset]::UtcNow.AddMinutes(10).ToUnixTimeSeconds()
$text = "holder: $own`nbranch: $branch`nuntil: $($deadline + $Minutes * 60)`n"
if ($null -eq $current) {
    try {
        if (Test-Path -LiteralPath $turn) { Remove-Item -LiteralPath $turn }
        $file = [System.IO.File]::Open($turn, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write)
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($text)
        $file.Write($bytes, 0, $bytes.Length)
        $file.Dispose()
    } catch [System.IO.IOException] {
        $current = Get-Turn
        $who = if ($current) { $current.Branch } else { 'Another worktree' }
        Write-Host "$who took the profiling turn first."
        exit 1
    }
} else {
    [System.IO.File]::WriteAllText($turn, $text)
}

# Runs that started before the turn still disturb it, so wait up to ten minutes for them to end. The turn's own
# minutes start after that.
$shown = $false
$runs = @(Get-OtherRuns)
while ($runs.Count -gt 0 -and [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() -lt $deadline) {
    if (-not $shown) {
        Write-Host "Waiting for $($runs.Count) run(s) from other worktrees to end."
        $shown = $true
    }
    Start-Sleep -Seconds 5
    $runs = @(Get-OtherRuns)
}
if ($runs.Count -gt 0) {
    Remove-Item -LiteralPath $turn
    Write-Host 'FAILED: these runs from other worktrees still run after ten minutes, so the turn was not taken:'
    $runs | ForEach-Object { Write-Host "  $_" }
    exit 1
}

$until = [DateTimeOffset]::UtcNow.AddMinutes($Minutes).ToUnixTimeSeconds()
[System.IO.File]::WriteAllText($turn, "holder: $own`nbranch: $branch`nuntil: $until`n")
Write-Host "The profiling turn is $branch's until $(Format-Time $until). Release it with -Release when done."
exit 0
