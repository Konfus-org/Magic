<#
.SYNOPSIS
Runs the checks a change must pass: a clean build, the tests, every sample headless, and every sample with a window,
ending in a screenshot of each to look at.

.DESCRIPTION
The steps run in order and the first failure ends the run with that step's exit code; a run that passes exits 0.
The build is incremental, so what is built already is reused, and the native libraries are built once per machine,
shared by every checkout (docs/GEMS.md, Native libraries). The build makes every warning an error, but those of
unused code and unreachable code (Directory.Build.props), so a clean build is one that exits 0. It logs with MSBuild's
plain console logger, so the native libraries' progress shows as it happens, which the terminal logger holds back
until each project ends. The build also fails on a file that CSharpier would change: tools/Scripts/Format.ps1 formats
a change before it is validated.
The tests run against that build, so running them alone (-Only Test) needs one. The Headless step runs every project at
once without a window under --fail-on-error and with the Vulkan validation layer on (Debug.IsValidationOn), each waiting for its world before it types exit, and
passes when each ends with 0; an error logged during a run exits 2, a run still going after -Seconds is killed and
fails, and a failed run's last output is printed. A run still going when the script fails or is stopped is killed
too. The Screenshot step runs
tools/Scripts/Screenshot.ps1 on each project and prints the images' paths last: open each and look at what it shows
before reporting the change as working. It needs a display and a GPU; the others do not. Runs from any current
directory.

.PARAMETER Configuration
The build configuration: Debug, Optimize or Release.

.PARAMETER Seconds
The longest each sample run may last, in seconds, before it is killed and fails: a ceiling, not a wait.

.PARAMETER Project
The .magic files the sample runs open, relative to the repository root; the samples' project, samples/*.magic, by
default.

.PARAMETER Only
The steps to run when not all of them: Build, Test, Headless, Screenshot, in that order whatever order they are given.

.EXAMPLE
tools/Scripts/Validate.ps1

.EXAMPLE
tools/Scripts/Validate.ps1 -Only Build,Headless
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Optimize', 'Release')]
    [string] $Configuration = 'Debug',
    [ValidateRange(1, [int]::MaxValue)]
    [int] $Seconds = 300,
    [string[]] $Project = @(),
    [ValidateSet('Build', 'Test', 'Headless', 'Screenshot')]
    [string[]] $Only = @('Build', 'Test', 'Headless', 'Screenshot')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# A native command's exit code is read below, never thrown (PowerShell 7.4 would otherwise throw on it).
$PSNativeCommandUseErrorActionPreference = $false
# The build's worker processes end with the build instead of lingering, one per core, for a quarter of an hour.
$env:MSBUILDDISABLENODEREUSE = '1'

. (Join-Path $PSScriptRoot 'RunLib.ps1')

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$solution = Join-Path (Join-Path $root 'src') 'Magic.slnx'
if ($Project.Count -eq 0) {
    $Project = @(Get-ChildItem (Join-Path $root 'samples') -Filter '*.magic' -File | Sort-Object FullName | ForEach-Object { $_.FullName })
    if ($Project.Count -eq 0) {
        Write-Output 'There are no projects under samples/ to run.'
        exit 1
    }
}
$screenshots = @()

# Starts every project headless at once, each waiting for its world before it types exit, then waits
# for each to end. Each run's output goes to a file, which is printed only when that run fails. A run still going after
# -Seconds is killed.
function Invoke-Headless {
    # The runs validate their Vulkan calls: the loader must find the layer.
    Set-ValidationLayerPath
    & (Join-Path $PSScriptRoot 'Profiling.ps1') -Wait
    # The projects run together, as one run: hold one run slot for them all.
    $slot = & (Join-Path $PSScriptRoot 'Profiling.ps1') -Slot
    $commands = Join-Path ([System.IO.Path]::GetTempPath()) ('Validate-' + [guid]::NewGuid() + '.txt')
    # A list, which holds each run from the moment it starts: the end of the step stops each run that is still going.
    $runs = New-Object System.Collections.Generic.List[object]
    $code = 0
    try {
        Set-Content -Path $commands -Value @('wait loaded', 'exit')
        Set-CrashDump $magic
        foreach ($one in $Project) {
            $projectPath = if ([System.IO.Path]::IsPathRooted($one)) { $one } else { Join-Path $root $one }
            $log = Join-Path ([System.IO.Path]::GetTempPath()) ('Validate-' + [guid]::NewGuid() + '.log')
            $process = Start-Process -FilePath $magic -ArgumentList "open `"$projectPath`" --headless true --fail-on-error --configure `"Debug.IsValidationOn=true`"" `
                -NoNewWindow -PassThru -RedirectStandardInput $commands -RedirectStandardOutput $log `
                -RedirectStandardError "$log.err"
            # Reading the handle keeps the exit code readable after the process ends.
            $null = $process.Handle
            $runs.Add([pscustomobject]@{ Project = $projectPath; Process = $process; Log = $log; Errors = "$log.err" })
        }

        $started = [System.Diagnostics.Stopwatch]::StartNew()
        foreach ($run in $runs) {
            # The wait is in short parts, so that a stop of the script reaches the end of the step at once.
            $hasEnded = $run.Process.WaitForExit(0)
            while (-not $hasEnded -and $started.ElapsedMilliseconds -lt $Seconds * 1000) {
                $hasEnded = $run.Process.WaitForExit(1000)
            }
            $result = 0
            if (-not $hasEnded) {
                Stop-Run $run.Process
                Write-Output "FAILED: $($run.Project) was still going after $Seconds s."
                $result = 1
            } elseif ($run.Process.ExitCode -ne 0) {
                Write-Output "FAILED: $($run.Project) exited $($run.Process.ExitCode)."
                $result = $run.Process.ExitCode
            }
            # The log and the stack that .NET prints when Magic crashes go to stderr, which is shown whole.
            $errors = @(Get-Content $run.Errors -ErrorAction SilentlyContinue)
            $errors
            if ($result -ne 0) {
                Get-Content $run.Log -Tail 60 -ErrorAction SilentlyContinue
                if ($hasEnded) { Write-NativeCrash $magic $run.Process $result $errors }
                if ($code -eq 0) { $code = $result }
            }
        }
    } finally {
        # A failure or a stop of the script after the runs started must not leave a run alive.
        foreach ($run in $runs) {
            Stop-Run $run.Process
            Remove-Item $run.Log, $run.Errors -ErrorAction SilentlyContinue
        }
        Remove-Item $commands -ErrorAction SilentlyContinue
        $slot.Dispose()
    }
    $global:LASTEXITCODE = $code
}

# Runs tools/Scripts/Screenshot.ps1 on each project and keeps the images' paths, its output.
function Invoke-Screenshot {
    foreach ($one in $Project) {
        $output = & (Join-Path $PSScriptRoot 'Screenshot.ps1') -Configuration $Configuration -Seconds $Seconds -Project $one
        $code = $LASTEXITCODE
        if ($code -ne 0) {
            $global:LASTEXITCODE = $code
            return
        }

        $script:screenshots += @($output)
    }

    $global:LASTEXITCODE = 0
}

$steps = @(
    @{
        Name = 'Build'
        Run = {
            & (Join-Path $PSScriptRoot 'Profiling.ps1') -Build {
                dotnet build $solution --configuration $Configuration -tl:off -p:CSharpier_Check=true
            }
        }
    }
    @{
        Name = 'Test'
        Run = {
            $slot = & (Join-Path $PSScriptRoot 'Profiling.ps1') -Slot
            try {
                dotnet test --solution $solution --configuration $Configuration --no-build
            } finally {
                $slot.Dispose()
            }
        }
    }
    @{ Name = 'Headless'; Run = { Invoke-Headless } }
    @{ Name = 'Screenshot'; Run = { Invoke-Screenshot } }
)

$code = 0
$failed = $null
$summary = @()
foreach ($step in $steps) {
    if ($Only -notcontains $step.Name) { continue }
    if ($step.Name -in 'Headless', 'Screenshot') {
        # Named here rather than at the start: on Windows it is Magic.exe, which the Build step may have just made.
        $magic = Get-MagicPath $Configuration
        if (-not (Test-Path $magic)) {
            Write-Output "There is no $magic to run: build first (tools/Scripts/Validate.ps1 -Only Build)."
            exit 1
        }
    }

    # Another branch's profiling turn must not be disturbed: wait for it to end before each step but the build, which
    # runs at idle priority instead.
    if ($step.Name -ne 'Build') { & (Join-Path $PSScriptRoot 'Profiling.ps1') -Wait }
    Write-Output ""
    Write-Output "==> $($step.Name)"
    $started = [System.Diagnostics.Stopwatch]::StartNew()
    & $step.Run
    $code = $LASTEXITCODE
    $summary += '{0,-10} exit {1} in {2:n0} s' -f $step.Name, $code, $started.Elapsed.TotalSeconds
    if ($code -ne 0) {
        $failed = $step.Name
        break
    }
}

Write-Output ""
foreach ($line in $summary) { Write-Output $line }
if ($null -eq $failed) {
    Write-Output 'PASSED'
} else {
    Write-Output "FAILED: $failed exited $code"
}
if ($screenshots.Count -gt 0) {
    Write-Output ""
    foreach ($path in $screenshots) { Write-Output "Screenshot: $path" }
    Write-Output 'Open each and look at what it shows before reporting the change as working.'
}
exit $code
