<#
.SYNOPSIS
Runs every visual test of the views of ReferenceViews.json against their Blender Cycles references and prints PASS or
FAIL for each view, hour and limit.

.DESCRIPTION
The views, their hours and their points are in ReferenceViews.json beside this script, and the limits are in
VisualTests.json. Each view is rendered at the pose of the entity it names, which the manifest of the references holds
and the Blender reference reads too, in the view's domain: the one that its project opens first, or the one that its
'domain' field names. For each view and hour:

1. The stored Cycles reference of each view and hour is read from tools/Reference/References. This run renders
   nothing: a reference that is not there, or that was rendered from a scene that has moved on, ends the run before
   Magic starts, and names the views to render again with tools/Scripts/UpdateReferences.ps1.
2. Magic loads one time for each project and hour, through Screenshot.ps1, and takes every view of it in that load.
   For each view and hour it opens the view's domain when the load does not hold it, sets the lights to the hour,
   puts the camera at the view, sends `flush` and waits for the picture to settle. Its window is at the size of VisualTests.json, so that a run on any display
   measures the same picture.
   The Quick tier takes the still frames at the view and a burst of frames at each of the two camera angles beside
   it. The Full tier takes the frames of a turn at each speed in VisualTests.json, of the strafe a view asks for,
   and of the sun moving to another hour as well. tools/Reference/MeasureDenoise.py measures how the light settles
   after each of those moves and how noisy the strip that the move brings into view is.
3. tools/Reference/Compare.py measures Magic's light against the reference, and Magic's own light at the other two
   camera angles.
4. Every measure writes its rows as { name, value, limit }, where the limit is a key of VisualTests.json, and the
   pictures it wrote. This script keeps them all in rows.json beside the run's folders and hands that file to
   tools/Scripts/JudgeVisualTests.ps1, which judges the rows, prints the tables and writes the report page. A changed
   limit can be judged again from the same file, with no run of Magic.

Before Magic runs, Compare.py projects every point of every chosen view at the pose and at the two camera angles
beside it. A point outside the picture, or nearer its edge than VisualTests.json's margin, ends the run in a second
and not after a render.

A point of a view can state the light it may hold at most, as the points of the sealed room do, and its leak is then a
row of its own. A view whose every point states one is measured at its own pose alone, because no row of it reads
another camera angle.

.PARAMETER View
The names of the views in ReferenceViews.json to test. All views when not given.

.PARAMETER Hour
The hours to test each view at. Each view's own hours when not given.

.PARAMETER Tier
Quick takes the still frames and the two camera angles beside the view. Full takes the turns, the strafe and the
light change as well, and judges every row. Quick when not given.

.PARAMETER Repeat
Runs each view and hour this many times and prints the spread of each row, which is what the tolerances are set from.
It is for the control: a run of more than one time gets no verdict against a control.

.PARAMETER Serial
Runs one load of Magic at a time. Without it, the loads of a run go at the same time, as many as MAGIC_RUN_SLOTS lets
and 3 at most, and a load that shared the GPU has no row of the GPU time of a frame.

.PARAMETER Validate
Runs Magic with Vulkan validation and sync validation on (Debug.IsSyncValidationOn). A validation error is an error in
Magic's log, so the run stops at the first one, and the warnings and errors row holds each validation warning. The run
ends with a fault when Magic did not validate. A run takes longer.

.PARAMETER Against
The folder of an earlier run, the control: a run of the merge target's code on this machine. Each row is compared
with the control's and prints BETTER, SAME or WORSE beside PASS or FAIL. A control of more than one run, from
-Repeat, gives each row its spread. Each run keeps its own folder, Screenshots/Reference/<date>-<time>-<commit>,
with its still frames, so a control is kept and used again until the merge target moves.

.PARAMETER Samples
Cycles' samples a pixel, in place of VisualTests.json's. A reference rendered at another number is stale.

.PARAMETER Stale
Compares with a stored reference that the scene has moved on from, which the table marks STALE. For a person who
knows that their change to the scene does not reach the picture.

.PARAMETER Configuration
The build configuration whose Magic runs. Optimize when not given: the waits count frames, and a Debug build draws
about a third of them in the same time.

.PARAMETER Blender
The path of blender.exe.

.PARAMETER Configure
Settings for each load of Magic, as Key=Value, such as ShadowMaps.MaxSpotLightShadowMaps=0: an A/B of a setting, or a tier,
is a run with it and a run without, not a rebuild.

.EXAMPLE
tools/Scripts/VisualTests.ps1 -View cabin-outside -Hour 12 -Tier Quick

.EXAMPLE
tools/Scripts/VisualTests.ps1 -View cabin-wall,cabin-outside -Hour 12,22
#>
[CmdletBinding()]
param(
    [string[]] $View,
    [string[]] $Hour,
    [ValidateSet('Quick', 'Full')]
    [string] $Tier = 'Quick',
    [ValidateRange(1, 10)]
    [int] $Repeat = 1,
    [string] $Against,
    [switch] $Serial,
    [switch] $Validate,
    [switch] $Stale,
    [ValidateRange(1, 100000)]
    [int] $Samples,
    [ValidateSet('Debug', 'Optimize', 'Release')]
    [string] $Configuration = 'Optimize',
    [string] $Blender,
    [string[]] $Configure = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scripts = Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $scripts 'ReferenceLib.ps1')
. (Join-Path $scripts 'CaptureLib.ps1')
. (Join-Path $scripts 'RunLib.ps1')
$script:RunConfiguration = $Configuration

# This script does not build, so a run of a build older than its C# would draw what no commit draws.
Assert-BuildCurrent $Configuration

# A list given to powershell -File comes in as one string of commas, so both lists are split again here.
$View = @($View | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$asked = @($Hour | ForEach-Object { $_ -split ',' } | Where-Object { $_ } |
    ForEach-Object { [double]::Parse($_, [Globalization.CultureInfo]::InvariantCulture) })

$Blender = Get-BlenderPath $Blender
if ($Against -and -not (Test-Path $Against)) { throw "No control run at $Against." }
# The name of this run's folder: when it started and the commit it ran, with -changed when the checkout held edits.
$repository = Get-RepositoryRoot
$commit = (git -C $repository rev-parse --short HEAD).Trim()
if (@(git -C $repository status --porcelain --untracked-files=no).Count -gt 0) { $commit += '-changed' }
$runName = "$(Get-Date -Format 'yyyyMMdd-HHmmss')-$commit"
$runRoot = $null
$views = Get-ReferenceViews $View
$settings = Read-Json (Join-Path $scripts 'VisualTests.json')
# The size of every picture of a run: the window is opened at it, and the references were rendered at it.
$picture = @("$($settings.picture.width)", "$($settings.picture.height)")
if (-not $Samples) { $Samples = $settings.cycles.samples }

# The stored reference of each view and hour that this run reads. Nothing is rendered here: a missing reference, or
# one that was rendered from a scene that has moved on, ends the run here, before the points are checked and before
# Magic starts.
$states = Get-ReferenceStates $views $asked $Samples $picture
Assert-ReferenceStates $states -AllowStale:$Stale

# The pose that each view's own reference was rendered at, from the manifest, so that a test run asks Magic for
# nothing. Every hour of a view is rendered at the same entity, so a difference between its hours is a reference that
# was rendered before the camera moved.
$poses = @{}
foreach ($each in $views) {
    $hoursOf = Get-ViewHours $each $asked
    $pose = Get-ReferencePose $each.name $hoursOf[0]
    foreach ($at in $hoursOf) {
        $other = Get-ReferencePose $each.name $at
        if (($other.position -join ',') -ne ($pose.position -join ',') -or
            ($other.rotation -join ',') -ne ($pose.rotation -join ',')) {
            throw ("The references of $($each.name) at $($hoursOf[0]) and at $at were rendered at different poses. " +
                'Render the view again with tools/Scripts/UpdateReferences.ps1.')
        }
    }
    $poses[$each.name] = $pose
}

# A point that falls outside the picture is a fault of the view's data, and Compare.py ends on it. Projecting every
# point of every chosen view here costs a second and saves a whole render.
$places = @{}
foreach ($each in $views) {
    $places[$each.name] = @(Get-Places $poses[$each.name] $settings.angleDegrees `
        -AtItsPoseAlone:(Test-LeakView $each))
}
$list = Join-Path (Get-WorkRoot) 'VisualTests-points.json'
Write-JsonList $list @($views | ForEach-Object { @{ view = $_.name; poses = $places[$_.name] } })
Invoke-Blender $Blender 'Compare.py' @('--check-points', $list) 300 |
    Where-Object { $_ -match 'points at' } | Write-Output

# The command that holds the day of a project at one hour: the day cycle of each light then keeps the sun at the hour
# and the moon opposite it.
function Get-LightCommands([double] $At) { return @("set Day.Hour $(Format-Number $At)") }

# Starts the measures of a job, each in a Blender of its own, and returns them for Complete-Measure: Magic against
# its reference, with the frames of the two camera angles beside the view in the same call, and the settling and the
# noise of each move. Each measure writes its rows and the pictures it wrote; this script judges none of them.
function Start-Measure([object] $job) {
    $notes = @()
    $pose = @($job.Pose.position + $job.Pose.rotation | ForEach-Object { Format-Number $_ })
    $metrics = Join-Path $job.Paths.Out 'metrics.json'
    $angles = Join-Path $job.Work 'angles.json'
    Write-JsonList $angles @($job.Places | Where-Object { $_.ContainsKey('side') } | ForEach-Object {
        @{ label = $_.label; pose = @($_.pose); frames = @($job.Frames[$_.side]) }
    })
    # Magic's terms are compared with the reference's Cycles passes when the reference has them
    # (UpdateReferences.ps1 -Passes).
    $terms = Join-Path $job.Work 'terms.json'
    [IO.File]::WriteAllText($terms, ($job.Terms | ConvertTo-Json))
    $withTerms = @()
    if (-not (Test-Path $job.Paths.Passes)) {
        $notes += "   no Cycles passes of $($job.Paths.Name), so no term rows: render them with " +
            'tools/Scripts/UpdateReferences.ps1 -Passes.'
    }
    elseif (-not (Test-Path $job.Paths.Glass)) {
        $notes += "   no glass mask of $($job.View.name), so no term rows: write it with " +
            'tools/Scripts/UpdateReferences.ps1 -Masks.'
    }
    else { $withTerms = @('--terms', $terms, '--passes', $job.Paths.Passes, '--glass', $job.Paths.Glass) }
    # The measurements of a job go before the measure writes them, so that no run reads the rows of an older run.
    Remove-Item -Force -ErrorAction Ignore $metrics
    $compare = Start-Blender $Blender 'Compare.py' (@('--view', $job.View.name, '--pose') + $pose +
        @('--reference', $job.Paths.Picture, '--mask', $job.Paths.Mask, '--out', $job.Paths.Out,
            '--json', $metrics) +
        @(if ($job.Places.Count -gt 1) { @('--angles', $angles) }) + $withTerms +
        @('--magic') + @($job.Frames['still'])) 900

    # The Quick tier makes no move, so nothing measures the settling or the noise of one.
    $denoise = $null
    $settled = $null
    if ($job.Moves.Count -gt 0) {
        $list = Join-Path $job.Work 'moves.json'
        Write-JsonList $list @($job.Moves | ForEach-Object {
            @{ label = $_.label; revealed = $_.revealed
                moving = @(if ($_.moving) { $job.Frames[$_.moving] })
                held = @($job.Frames[$_.held]); still = @($job.Frames[$_.still]) }
        })
        # The frames of the moves take the same look as the comparison's pictures, and AgX is Blender's own curve,
        # so this measure runs under Blender too.
        $settled = Join-Path $job.Paths.Out 'denoise.json'
        Remove-Item -Force -ErrorAction Ignore $settled
        $denoise = Start-Blender $Blender 'MeasureDenoise.py' @('--moves', $list, '--out', $job.Paths.Out,
            '--json', $settled) 1800
    }
    return [pscustomobject]@{ Job = $job; Notes = $notes; Metrics = $metrics; Compare = $compare; Settled = $settled
        Denoise = $denoise }
}

# Waits for the measures of a job that Start-Measure started, and adds their rows and the two rows that Magic
# measures itself to the rows of the run.
function Complete-Measure([object] $started) {
    $job = $started.Job
    $pictures = [Collections.Generic.List[object]]::new()
    $started.Notes | Write-Output
    Wait-Blender $started.Compare |
        Where-Object { $_ -match '^(ratio|side|preview|flip|metrics|terms|noise|suspects|exposure)' } | Write-Output
    $measured = @(Read-Json $started.Metrics)
    if ($started.Denoise) {
        Wait-Blender $started.Denoise | Out-Null
        if (-not (Test-Path $started.Settled)) { throw "MeasureDenoise.py wrote no measurements for '$($job.Name)'." }
        $measured += @(Read-Json $started.Settled)
    }

    foreach ($written in $measured) {
        foreach ($row in @($written.rows)) {
            $rows.Add([pscustomobject]@{
                job = $job.Name; run = $job.Run; name = $row.name; limit = $row.limit; value = [double] $row.value
                note = if (Test-Field $row 'note') { $row.note } else { '' }
            })
        }
        if (Test-Field $written 'pictures') { @($written.pictures) | ForEach-Object { $pictures.Add($_) } }
    }

    # The two measures that Magic makes itself: the warnings and errors that `query log` counted during the job, and
    # the GPU time that `query stats gpu` wrote.
    $rows.Add([pscustomobject]@{ job = $job.Name; run = $job.Run; name = 'warnings and errors in the log'
        limit = 'logWarnings'; value = [double] $job.Warnings; note = '' })
    if ($job.Warnings -gt 0) { Write-Output "    see $(Join-Path $job.Paths.Out 'magic.log')" }

    # The GPU time of a frame, the mean of one second at the view before the first screenshot. A load that went at
    # the same time as another load of the run shared the GPU with it, so it has no such row.
    $stats = (Get-Content -Raw (Join-Path $job.Work 'stats.json') | ConvertFrom-Json).stats
    $frame = @($stats | Where-Object { $_ -like '*gpu.frame.duration: *' })
    if ($frame.Count -gt 0 -and $job.Alone) {
        $rows.Add([pscustomobject]@{ job = $job.Name; run = $job.Run; name = 'GPU time of a frame in ms'
            limit = 'gpuFrameMs'; value = [double] (($frame[0] -split ': ')[1] -split ' ')[0]; note = '' })
    }

    if ($job.Run -eq 1) {
        $results.Add([pscustomobject]@{ name = $job.Name; view = $job.View.name; hour = $job.Hour
            folder = $job.Paths.Out; seconds = $job.Seconds; stale = $job.Stale; pictures = @($pictures) })
    }
    Remove-Item -Recurse -Force $job.Work -ErrorAction SilentlyContinue

    # A run keeps the still frames of each view and hour, and no other: the frames of a Full run of every view and
    # hour are about 115 GB.
    $kept = @($job.Frames['still'])
    @($job.Frames.Values | ForEach-Object { $_ }) + @($job.Terms.Values | ForEach-Object { $_ }) |
        Where-Object { $kept -notcontains $_ } | Remove-Item -Force -ErrorAction SilentlyContinue
}

# Waits for the first load of Magic that ends, of the loads that the loop below started, and returns it with the lines
# that it printed. A load that ended does not wait for an older load that still runs.
function Wait-Load {
    while ($true) {
        $load = $pending | Where-Object { $_.Run.Process.HasExited } | Select-Object -First 1
        if ($load) { break }
        Start-Sleep -Milliseconds 500
    }
    $null = $pending.Remove($load)
    $load.Text = @(Wait-ScriptFile $load.Run)
    return $load
}

# Gives each job of a load of Magic that ended its frames and its pictures, and measures the jobs. $isAlone is false
# when other loads of this run went at the same time.
function Complete-Load([object] $load, [bool] $isAlone) {
    $here = $load.Here
    $names = $load.Names
    $log = $load.Log
    $pass = $load.Pass
    $text = $load.Text
    $seconds = ($load.Run.Process.ExitTime - $load.Run.Process.StartTime).TotalSeconds
    Write-Output ([string]::Format($script:Invariant, '   the load of Magic took {0:0} s for {1} job(s).',
        $seconds, $here.Count))

    # A run that asked to validate and did not proves nothing about validation: the GPU line names it.
    if ($Validate -and -not ($text | Where-Object { $_ -match 'validating with sync validation' })) {
        throw "The load of '$names' did not validate with sync validation: read the GPU line of $log."
    }
    # The log holds each line that the run printed. Only the paths that Magic's screenshots have are taken from
    # it, so a line of the log that ends in the name of a picture is not one of them.
    $taken = @(Select-ScreenshotPath $text (Get-MagicPath $Configuration))
    $pfms = @($taken | Where-Object { $_.EndsWith('.pfm') } | Sort-Object { Split-Path -Leaf $_ })
    # The screen pictures of the commands come first. Screenshot.ps1's own picture of the end comes last, when Magic
    # wrote it before it quit: the run does not wait for it, because it belongs to no job.
    $pngs = @($taken | Where-Object { $_.EndsWith('.png') } | Sort-Object { Split-Path -Leaf $_ })
    $wantFrames = ($here | ForEach-Object { $_.Capture.Labels.Count } | Measure-Object -Sum).Sum
    $wantPictures = ($here | ForEach-Object { $_.Capture.Pictures.Count } | Measure-Object -Sum).Sum
    $firstError = $text | Where-Object { $_ -match '\[Error\]' } | Select-Object -First 1
    if ($firstError) {
        throw "The load of '$names' stopped at an error in Magic's log: $($firstError.Trim()) See $log."
    }
    if ($pfms.Count -ne $wantFrames) {
        throw "The load of '$names' wrote $($pfms.Count) HDR frames, not $wantFrames; see $log."
    }
    if ($pngs.Count -ne $wantPictures -and $pngs.Count -ne $wantPictures + 1) {
        throw "The load of '$names' wrote $($pngs.Count) screen pictures, not $wantPictures; see $log."
    }

    # Each job takes its frames and pictures in the order the load took them, and the warnings and errors that
    # Magic logged since the job before it.
    $nextFrame = 0
    $nextPicture = 0
    $counted = 0
    $loaded = [Collections.Generic.List[object]]::new()
    foreach ($taken in $here) {
        $capture = $taken.Capture
        $each = $taken.View
        $at = $taken.Hour
        $name = "$($each.name) at $at"
        $frames = @{}
        for ($i = 0; $i -lt $capture.Labels.Count; $i++) {
            $label = $capture.Labels[$i]
            if (-not $frames.ContainsKey($label)) { $frames[$label] = [Collections.Generic.List[string]]::new() }
            $frames[$label].Add($pfms[$nextFrame + $i])
        }
        $nextFrame += $capture.Labels.Count
        $terms = @{ indirect = @($frames['indirect']) }
        for ($i = 0; $i -lt $capture.Pictures.Count; $i++) {
            $terms[$capture.Pictures[$i]] = $pngs[$nextPicture + $i]
        }
        $nextPicture += $capture.Pictures.Count

        # Each run keeps its own folder beside Magic's screenshots, and each view and hour a folder in it with its
        # measurements, its pictures and its frames, so an earlier run stays to be compared with.
        if (-not $script:runRoot) {
            $script:runRoot = Join-Path (Join-Path (Split-Path -Parent $pfms[0]) 'Reference') $runName
        }
        $paths = Get-ReferencePaths $each.name $at $script:runRoot $pass
        New-Item -ItemType Directory -Force $paths.Out | Out-Null
        $kept = Join-Path $paths.Out 'frames'
        New-Item -ItemType Directory -Force $kept | Out-Null
        foreach ($label in @($frames.Keys)) {
            $frames[$label] = [Collections.Generic.List[string]] @($frames[$label] | ForEach-Object {
                Move-Item $_ $kept -PassThru | ForEach-Object { $_.FullName }
            })
        }
        foreach ($term in @($terms.Keys)) {
            $terms[$term] = @($terms[$term] | ForEach-Object {
                if (Test-Path $_) { Move-Item $_ $kept -PassThru | ForEach-Object { $_.FullName } }
                else { Join-Path $kept (Split-Path -Leaf $_) }
            })
            if ($term -ne 'indirect') { $terms[$term] = $terms[$term][0] }
        }
        # Magic keeps only its last log files, so the log of the load is kept with each job's measurements.
        $logged = Get-Content -Raw (Join-Path $taken.Work 'log.json') | ConvertFrom-Json
        Copy-Item $logged.path (Join-Path $paths.Out 'magic.log')
        $warnings = $logged.warnings + $logged.errors - $counted
        $counted = $logged.warnings + $logged.errors

        # Magic's picture must be the size the references were rendered at, because the two are compared pixel
        # by pixel.
        $size = (Get-Content $frames['still'][0] -TotalCount 2)[1] -split ' '
        if (($size -join 'x') -ne ($picture -join 'x')) {
            throw ("The run of '$name' wrote a picture of $($size -join ' x '), and the references are of " +
                "$($picture -join ' x '): set picture in VisualTests.json to the size the window writes, and " +
                'render the references again with tools/Scripts/UpdateReferences.ps1.')
        }
        $jobs.Add([pscustomobject]@{
            Name = $name
            Run = $pass
            View = $each
            Hour = $at
            Pose = $poses[$each.name]
            Places = $capture.Places
            Moves = $capture.Moves
            Frames = $frames
            Terms = $terms
            Work = $taken.Work
            Paths = $paths
            Seconds = $seconds / $here.Count
            Warnings = $warnings
            Stale = $states[$paths.Name] -eq 'stale'
            Alone = $isAlone
        })
        $loaded.Add($jobs[$jobs.Count - 1])
    }

    # A job of the Full tier runs two measures, so fewer of its jobs go at the same time.
    $atOnce = if ($Tier -eq 'Full') { 3 } else { 5 }
    $measuring = Get-Date
    for ($first = 0; $first -lt $loaded.Count; $first += $atOnce) {
        $last = [Math]::Min($first + $atOnce, $loaded.Count) - 1
        $measures = @($loaded[$first..$last] | ForEach-Object { Start-Measure $_ })
        try { foreach ($measure in $measures) { Complete-Measure $measure } }
        finally {
            # A measure that failed leaves the others of its group to stop here.
            $measures | ForEach-Object { $_.Compare, $_.Denoise } | Where-Object { $_ } |
                ForEach-Object { Stop-Run $_.Process }
        }
    }
    Write-Output ([string]::Format($script:Invariant, '   the measures took {0:0} s for {1} job(s).',
        ((Get-Date) - $measuring).TotalSeconds, $loaded.Count))
    # Screenshot.ps1's own picture of the end of the load belongs to no job.
    if ($pngs.Count -gt $wantPictures) { Remove-Item -Force -ErrorAction SilentlyContinue $pngs[$wantPictures] }
}

# Magic loads one time for each project, hour and repeat, and takes every view of it in that load: the load is most of
# the time of a run. A job opens its view's domain only when that is not the domain that the load holds. The renderer
# keeps light in world space from frame to frame, so each job's commands send `flush`, after which the renderer starts
# with none, as a new load does. Each job's commands put the camera at its pose and wait for the picture to settle
# there. The loads of a run go a few at the same time, the repeats of a load too. The jobs of a load are measured as
# soon as it ends, a few at the same time, and only their still frames stay, so the disk holds the frames of the loads
# that go at the same time, and no more.
$rows = [Collections.Generic.List[object]]::new()
$results = [Collections.Generic.List[object]]::new()
$jobs = [Collections.Generic.List[object]]::new()
# The loads of a run go at the same time, as many as the machine lets runs of Magic go (MAGIC_RUN_SLOTS, 1 when not
# set), and 3 at most: each load keeps the frames of its jobs on the disk and has its own part of the GPU's memory.
$slots = 1
if ($env:MAGIC_RUN_SLOTS -and -not $Serial) { $slots = [Math]::Max(1, [Math]::Min(3, [int] $env:MAGIC_RUN_SLOTS)) }
$pending = [Collections.Generic.List[object]]::new()
try {
    for ($pass = 1; $pass -le $Repeat; $pass++) {
        $planned = @(foreach ($each in $views) {
            foreach ($at in Get-ViewHours $each $asked) { [pscustomobject]@{ View = $each; Hour = $at } }
        }) | Sort-Object { $_.View.project }, Hour, { $_.View.name }
        $groups = @($planned | Group-Object { "$($_.View.project)|$($_.Hour)" })
        $isAlone = $slots -eq 1 -or ($groups.Count * $Repeat) -eq 1
        foreach ($group in $groups) {
            $project = $group.Group[0].View.project
            $here = [Collections.Generic.List[object]]::new()
            $lines = [Collections.Generic.List[string]]::new()
            $lastHour = $null
            $heldDomain = $null
            foreach ($planning in $group.Group) {
                $each = $planning.View
                $at = $planning.Hour
                $changed = if ($Tier -eq 'Full') {
                    Get-LightCommands (($at + $settings.lightChangeHours) % 24)
                } else { @() }
                $work = Join-Path (Get-WorkRoot) "VisualTests-$($each.name)-$at-$pass"
                New-Item -ItemType Directory -Force $work | Out-Null
                $lights = @(Get-LightCommands $at)
                # A job after a Full job, whose light change moved the hour, waits for the light to settle before its
                # own settle wait.
                if ($null -ne $lastHour -and $Tier -eq 'Full') {
                    $lights += @("wait $($settings.waitFrames.light)",
                        "wait $(Format-Number $settings.waitSeconds.light)s")
                }
                $capture = Get-RunCommands $each $poses[$each.name] $settings $Tier $lights `
                    (Join-Path $work 'stats.json') $changed
                # `open` returns before the domain is in, so the job's commands wait for it to load and to draw. A job
                # whose domain the load holds opens nothing.
                $domain = Get-ViewDomain $each
                $opens = @(if ($null -eq $heldDomain) { Get-OpenCommands $project $domain }
                    elseif ($domain -ne $heldDomain) { "open $domain", 'wait loaded' })
                $heldDomain = $domain
                if ($opens.Count -gt 0) { $lines.AddRange([string[]] ($opens + 'wait drawn')) }
                $lines.AddRange([string[]] @($capture.Commands))
                # The last line of each job writes how many warnings and errors Magic has counted in its log so far.
                $lines.Add("query log --out `"$(Join-Path $work 'log.json')`"")
                $here.Add([pscustomobject]@{ View = $each; Hour = $at; Work = $work; Capture = $capture })
                $lastHour = $at
            }
            $names = ($here | ForEach-Object { "$($_.View.name) at $($_.Hour)" }) -join ', '
            Write-Output "== $names$(if ($Repeat -gt 1) { ", run $pass" })"

            # Every frame of the load is on the disk at the same time, as floats, before any is measured, and so
            # are the frames of the loads that still go.
            $frameBytes = [long] $settings.picture.width * $settings.picture.height * 12
            $going = @($here) + @($pending | ForEach-Object { $_.Here })
            $frameCount = ($going | ForEach-Object { $_.Capture.Labels.Count } | Measure-Object -Sum).Sum
            $needed = $frameCount * $frameBytes + 2GB
            $free = ([IO.DriveInfo] (Split-Path -Qualifier (Get-RepositoryRoot))).AvailableFreeSpace
            if ($free -lt $needed) {
                throw ([string]::Format($script:Invariant,
                    'The load of {0} needs {1:0.0} GB of disk and {2:0.0} GB is free.', $names, $needed / 1GB,
                    $free / 1GB))
            }

            # Screenshot.ps1 runs in a process of its own, so that what the run prints is kept in a file. Magic stops
            # at the first error it logs, such as a shader that does not compile, and the run stops with it: a picture
            # drawn with a part left out measures nothing. -WriteSeconds 2: the picture that Screenshot.ps1 takes at
            # its end belongs to no job. -Settle 0: the run settles after the commands have put the camera at a view,
            # not before them. The time limit grows with the jobs of the load.
            $quoted = ($lines | ForEach-Object { "'" + $_.Replace("'", "''") + "'" }) -join ', '
            $runner = Join-Path $here[0].Work 'run.ps1'
            # Not $configure: PowerShell's names ignore case, so it would be the parameter itself.
            $settingsAsked = @($Configure) + @(if ($Validate) { 'Debug.IsSyncValidationOn=true' })
            $settingsArgument = if ($settingsAsked.Count -gt 0) {
                $asked = ($settingsAsked | ForEach-Object { "'" + $_.Replace("'", "''") + "'" }) -join ', '
                " -Configure @($asked)"
            } else { '' }
            Set-Content $runner ("& '$(Join-Path $scripts 'Screenshot.ps1')' -Configuration $Configuration " +
                "-Settle 0 -WriteSeconds 2 -Seconds $(600 + 600 * $here.Count) -Size $($picture -join ',') " +
                "-Project '$project'$settingsArgument -Commands @($quoted)")
            # When as many loads go as the machine lets, the next load starts as soon as one of them ends, and the
            # jobs of the load that ended are measured while Magic runs the next.
            $ended = if ($pending.Count -ge $slots) { Wait-Load }
            $pending.Add([pscustomobject]@{ Here = $here; Names = $names; Pass = $pass; Text = $null
                Log = (Join-Path $here[0].Work 'run.log')
                Run = (Start-ScriptFile $runner (Join-Path $here[0].Work 'run.log')) })
            if ($ended) { Complete-Load $ended $isAlone }
        }
    }
    while ($pending.Count -gt 0) { Complete-Load (Wait-Load) $isAlone }
} finally {
    # A load or a measure that failed leaves the other loads to stop here.
    $pending | ForEach-Object { Stop-Run $_.Run.Process }
}

# Every row of the run in one file, which the judge reads. A person judges the same file again after a change to a
# limit or a tolerance, with no run of Magic: tools/Scripts/JudgeVisualTests.ps1 -Run <folder>.
$runFolder = Split-Path -Parent $jobs[0].Paths.Out
$written = Join-Path $runFolder 'rows.json'
Write-Json $written ([pscustomobject]@{ tier = $Tier; jobs = @($results); rows = @($rows) })
Write-Output "rows:      $written"

& (Join-Path $scripts 'JudgeVisualTests.ps1') -Run $written -Against $Against
exit $LASTEXITCODE
