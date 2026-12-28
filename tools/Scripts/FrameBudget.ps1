<#
.SYNOPSIS
Measures the frame time of the cabin sample at held views, and compares it with the frame budget.

.DESCRIPTION
One run of Magic with no frame cap, in a 1920x1080 window or full screen (-Mode), on -Display. The run holds the
camera and the hour, and for each view of -View it goes to the view, waits -Settle seconds and measures -MeasureSeconds
seconds with `query metrics all`. For each view the script prints the mean, the 99th percentile and the worst frame, the
same three for the GPU time of a frame, and the passes that take the most GPU time in a frame. The budget is 5.0 ms in
Debug and 2.5 ms in the other configurations (the rendering skill, The ranked rules). The script exits 1 when the 99th
percentile frame of a view is over the budget.

Take a profiling turn first (tools/Scripts/Profiling.ps1), so that no other run shares the GPU. The script does not
build. Needs a display and a GPU. Runs from any current directory.

.PARAMETER Configuration
The build configuration whose Magic runs: Debug, Optimize or Release.

.PARAMETER Display
The display that the window opens on, as Run.ps1 -Display. Only full screen on a display that the GPU of the run
drives has no stalls of the window system (docs/TOOLS.md).

.PARAMETER Mode
Windowed opens a 1920x1080 window. Fullscreen fills the display at its own size, without a border.

.PARAMETER View
The reference views to measure, in the order of the run.

.PARAMETER Hour
The time of day that the run holds, from 0 to 24.

.PARAMETER Settle
How many seconds pass at a view before its measurement starts, for the exposure and the histories to settle.

.PARAMETER MeasureSeconds
How many seconds the measurement of a view lasts.

.PARAMETER Top
How many passes each view lists.

.PARAMETER Configure
More settings that the run starts with, as `Category.Member=value`.

.EXAMPLE
tools/Scripts/FrameBudget.ps1 -Configuration Optimize

.EXAMPLE
tools/Scripts/FrameBudget.ps1 -Display 0 -Mode Fullscreen

.EXAMPLE
tools/Scripts/FrameBudget.ps1 -Configuration Debug -View cabin-trees -Configure 'Rendering.Shadows.MaxSpotMaps=0'
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Optimize', 'Release')]
    [string] $Configuration = 'Optimize',
    [ValidateRange(0, 16)]
    [int] $Display = 1,
    [ValidateSet('Windowed', 'Fullscreen')]
    [string] $Mode = 'Windowed',
    [string[]] $View = @('cabin-room', 'cabin-outside', 'cabin-trees'),
    [ValidateRange(0, 24)]
    [double] $Hour = 12,
    [ValidateRange(1, 600)]
    [int] $Settle = 8,
    [ValidateRange(1, 600)]
    [int] $MeasureSeconds = 20,
    [ValidateRange(0, 100)]
    [int] $Top = 8,
    [string[]] $Configure = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# The metrics of a view print again each -MeasureSeconds seconds. So the settle time of the next view must end before
# they do, or the log holds one more measurement than there are views.
if ($Settle -ge $MeasureSeconds) {
    Write-Host "FAILED: -Settle ($Settle) must be less than -MeasureSeconds ($MeasureSeconds)."
    exit 1
}

$scene = (Get-Content -Raw (Join-Path $PSScriptRoot 'VisualTests.json') | ConvertFrom-Json).scene
$invariant = [System.Globalization.CultureInfo]::InvariantCulture
$budgetMs = 2.5
if ($Configuration -eq 'Debug') { $budgetMs = 5.0 }

# The player keeps its controller alone, so that the camera does not turn, and the day holds at the hour.
$commands = @('wait loaded', "set player.scriptcontainer '[{`"id`":$($scene.controllerScript)}]'",
    "set Day.Hour $($Hour.ToString($invariant))")
$known = Get-Content -Raw (Join-Path $PSScriptRoot 'ReferenceViews.json') | ConvertFrom-Json
foreach ($name in $View) {
    $found = @($known | Where-Object { $_.name -eq $name })
    if ($found.Count -eq 0) { throw "No view '$name' is in ReferenceViews.json." }
    $entity = $found[0].entity
    # The log of a view starts again at the view, so its one block holds only frames of the view.
    $commands += @("go-to $entity", "wait ${Settle}s", "query metrics all --every $MeasureSeconds",
        "wait $($MeasureSeconds + 1)s")
}
$commands += 'exit'

$settings = @("Window.Mode=$Mode", 'Window.WindowedSize=1920 1080', 'Window.MaxFrameRate=0',
    'Window.UnfocusedMaxFrameRate=0') + $Configure
$limit = 120 + ($View.Count * ($Settle + $MeasureSeconds + 2))
$log = @(& (Join-Path $PSScriptRoot 'Run.ps1') -Configuration $Configuration -Seconds $limit -Display $Display `
        -Configure $settings -Commands $commands *>&1 | ForEach-Object { "$_" })
if ($LASTEXITCODE -ne 0) {
    $log | Select-Object -Last 30 | Write-Host
    Write-Host "FAILED: the run exited $LASTEXITCODE."
    exit 1
}

# A run that logs an error does not draw the whole picture, so its times are not the picture's.
$errors = @($log | Where-Object { $_ -match '\] \[Error\]' })
if ($errors.Count -gt 0) {
    $errors | Select-Object -First 10 | Write-Host
    Write-Host "FAILED: the run logged $($errors.Count) errors."
    exit 1
}

# The blocks of the log, one for each view: each histogram line as its name, mean, count a second, 99th percentile
# and maximum.
$pattern = '^(?<name>magic\.\S+?)(?: (?<tags>.+?))?: (?<mean>[\d.]+) ms, (?<rate>[\d.]+)/s, p99 (?<p99>[\d.]+) ms, max (?<max>[\d.]+) ms'
$blocks = New-Object System.Collections.Generic.List[object]
foreach ($line in $log) {
    if ($line -like '*Metrics, all, over*') { $blocks.Add((New-Object System.Collections.Generic.List[object])); continue }
    if ($blocks.Count -eq 0 -or $line -notmatch $pattern) { continue }
    $blocks[$blocks.Count - 1].Add([pscustomobject]@{
            Name = $Matches['name']; Tags = [string] $Matches['tags']
            Mean = [double]::Parse($Matches['mean'], $invariant); Rate = [double]::Parse($Matches['rate'], $invariant)
            P99 = [double]::Parse($Matches['p99'], $invariant); Max = [double]::Parse($Matches['max'], $invariant)
        })
}
if ($blocks.Count -ne $View.Count) {
    Write-Host "FAILED: the log holds $($blocks.Count) measurements for $($View.Count) views."
    exit 1
}

$gpu = @($log | Where-Object { $_ -like '*] GPU: *' } | Select-Object -First 1) -replace '^.*\] GPU: ', '' -replace ' \(Vulkan.*$', ''
# Full screen takes the size of the display.
$size = @($log | Where-Object { $_ -match 'Window images: \d+ of \d+x\d+' } | Select-Object -Last 1) -replace
    '^.*images: \d+ of (\d+x\d+).*$', '$1'
$hour = $Hour.ToString($invariant)
Write-Output "Frame budget, $Configuration, $size $Mode on display $Display, hour $hour, $budgetMs ms: $gpu"
$isOver = $false
for ($i = 0; $i -lt $View.Count; $i++) {
    $rows = $blocks[$i]
    $frame = $rows | Where-Object { $_.Name -eq 'magic.core.frame.duration' } | Select-Object -First 1
    $gpuFrame = $rows | Where-Object { $_.Name -like '*.gpu.frame.duration' } | Select-Object -First 1
    if (-not $frame -or -not $gpuFrame) {
        Write-Host "FAILED: the measurement of $($View[$i]) has no frame time."
        exit 1
    }
    $verdict = 'in budget'
    if ($frame.P99 -gt $budgetMs) { $verdict = 'OVER'; $isOver = $true }
    Write-Output ([string]::Format($invariant,
            '{0}: frame {1:0.00} ms mean, {2:0.00} p99, {3:0.00} worst ({4:0} fps); ' +
            'GPU {5:0.00} ms mean, {6:0.00} p99, {7:0.00} worst: {8}',
            $View[$i], $frame.Mean, $frame.P99, $frame.Max, $frame.Rate,
            $gpuFrame.Mean, $gpuFrame.P99, $gpuFrame.Max, $verdict))
    # A pass that runs more than one time in a frame counts each time.
    $passes = @($rows | Where-Object { $_.Name -like '*.gpu.pass.duration' } |
        ForEach-Object { [pscustomobject]@{ Name = $_.Tags; Ms = $_.Mean * $_.Rate / $frame.Rate; Times = $_.Rate / $frame.Rate } } |
        Sort-Object Ms -Descending)
    $sum = ($passes | Measure-Object Ms -Sum).Sum
    Write-Output ([string]::Format($invariant, '    {0} passes, {1:0.00} ms', [Math]::Round(($passes | Measure-Object Times -Sum).Sum), $sum))
    foreach ($pass in $passes | Select-Object -First $Top) {
        Write-Output ([string]::Format($invariant, '    {0,6:0.00} ms  {1} (x{2:0.#})', $pass.Ms, $pass.Name, $pass.Times))
    }
    $hooks = @($rows | Where-Object { $_.Name -like '*.gem.hook.duration' -and $_.Tags -notlike '* Present' } |
        ForEach-Object { $_.Mean * $_.Rate / $frame.Rate })
    Write-Output ([string]::Format($invariant, '    CPU: {0:0.00} ms in the gems'' hooks without Present', ($hooks | Measure-Object -Sum).Sum))
}

if ($isOver) { exit 1 }
exit 0
