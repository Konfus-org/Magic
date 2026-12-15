<#
.SYNOPSIS
Renders the Blender Cycles reference of each view of ReferenceViews.json and stores it in the repository. This is the
one script that runs Cycles.

.DESCRIPTION
A view's camera is an entity of the view's domain with the tag render-reference, and its hours and its named points
are in ReferenceViews.json beside this script, keyed by the view's name. The view's domain is the one that its
project opens first, or the one that its 'domain' field names. Magic resolves that entity's pose; this script
gives it to Blender with the job and keeps it in the manifest, so the pose has one source. The reference of a view
and hour is tools/Reference/References/<view>-<hour>.exr, a linear HDR picture, with its mask beside it and a
preview picture under tools/Reference/Previews. The manifest of that folder holds what each reference was rendered from.

Run it by hand after a change to the scene: the materials, the models, the lights, the camera of a view, the hours, or
the code that builds the scene in Blender. With no option it renders what is missing or was rendered from a scene that
moved on, and leaves the rest. A reference is stale only when what can reach its view changed: its camera, its render,
an entity within its reach or one that lights the whole scene, or a file of the scene that no entity names
(Get-SceneHash in ReferenceLib.ps1). A tag, or an entity that moves far from each view, makes no reference stale. The visual tests never render: they read these files, and stop when one is missing or
stale (tools/Scripts/VisualTests.ps1).

It builds Magic one time and gives Blender the program of that build (`--magic`), which Blender starts with no window
for the camera of each view and the light of each hour. The add-on in Blender builds nothing.

The references are large pictures that git keeps with Git LFS. A new clone needs `git lfs install` one time, and the
checkout step of a CI job needs `lfs: true`.

.PARAMETER View
The names of the views to render. All views when not given.

.PARAMETER Hour
The hours to render each view at. Each view's own hours when not given.

.PARAMETER Samples
Cycles' samples a pixel, in place of VisualTests.json's. A reference rendered at another number is stale.

.PARAMETER All
Renders every chosen view and hour again, even the references that are current.

.PARAMETER Masks
Writes the masks of the sky and of the glass of each chosen view, from the pose that its references were rendered at,
and renders no picture. It takes seconds a view, and it changes no reference and no hash. Use it when a mask is
missing, or after a change to BuildScene.py that only writes masks.

.PARAMETER Passes
Also writes Cycles' light and surface passes of each chosen view and hour, in the same render, into
<view>-<hour>-passes.exr beside the reference. A reference that is current but has no passes file is rendered again.
A reference whose passes file is already there gets its passes again each time it is rendered, so the two stay of
one render. The visual tests compare Magic's terms with them (tools/Reference/Terms.py).

.PARAMETER Restamp
Writes the hashes of the scene as it is now into the manifest for each chosen reference that is there, and renders
nothing. Use it only for references that you know are of the scene as it is, such as after a change to how the hashes
are made. A reference that it stamps is current until the scene moves on again.

.PARAMETER Blender
The path of blender.exe.

.EXAMPLE
tools/Scripts/UpdateReferences.ps1

.EXAMPLE
tools/Scripts/UpdateReferences.ps1 -View cabin-room,cabin-outside -Hour 12 -Samples 64

.EXAMPLE
tools/Scripts/UpdateReferences.ps1 -View cabin-room -Hour 12 -Passes

.EXAMPLE
tools/Scripts/UpdateReferences.ps1 -Masks

.EXAMPLE
tools/Scripts/UpdateReferences.ps1 -Restamp
#>
[CmdletBinding()]
param(
    [string[]] $View,
    [string[]] $Hour,
    [ValidateRange(1, 100000)]
    [int] $Samples,
    [switch] $All,
    [switch] $Passes,
    [switch] $Masks,
    [switch] $Restamp,
    [string] $Blender
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scripts = Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $scripts 'ReferenceLib.ps1')
. (Join-Path $scripts 'RunLib.ps1')

# A list given to powershell -File comes in as one string of commas, so both lists are split again here.
$View = @($View | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$asked = @($Hour | ForEach-Object { $_ -split ',' } | Where-Object { $_ } |
    ForEach-Object { [double]::Parse($_, [Globalization.CultureInfo]::InvariantCulture) })

$settings = Read-Json (Join-Path $scripts 'VisualTests.json')
if (-not $Samples) { $Samples = $settings.cycles.samples }
# The references are rendered at the size that the visual tests' window writes, so that Magic's picture and the
# reference hold the same pixels.
$size = @("$($settings.picture.width)", "$($settings.picture.height)")
$Blender = Get-BlenderPath $Blender

# Magic resolves the camera of each view and answers the light of each hour, so this run needs a built Magic. It is
# built one time here, and Blender gets the program of that build: nothing in Blender builds.
& (Join-Path $scripts 'Validate.ps1') -Only Build
if ($LASTEXITCODE -ne 0) { throw "The build of Magic failed with exit code $LASTEXITCODE." }
$magic = Get-MagicPath

$views = Get-ReferenceViews $View -CheckTags
$states = Get-ReferenceStates $views $asked $Samples $size
$manifest = Read-ReferenceManifest

# With -Masks, the masks of each chosen view, at the pose of its first hour, and no picture. Every hour of a view masks
# the same pixels.
if ($Masks) {
    # One build of the scene holds one domain, so the views of each domain get a run of Blender of their own.
    foreach ($world in @($views | ForEach-Object { Get-ViewWorld $_ } | Sort-Object -Unique)) {
        $list = Join-Path (Get-WorkRoot) 'UpdateReferences-masks.json'
        Write-JsonList $list @($views | Where-Object { (Get-ViewWorld $_) -eq $world } | ForEach-Object {
            $at = @(Get-ViewHours $_ $asked)[0]
            $paths = Get-ReferencePaths $_.name $at
            $pose = Get-ReferencePose $_.name $at
            @{ view = $_.name; hour = $at; mask = $paths.Mask; glass = $paths.Glass
                pose = [ordered]@{ position = $pose.position; rotation = $pose.rotation } }
        })
        & (Join-Path $scripts 'Profiling.ps1') -Wait
        $slot = & (Join-Path $scripts 'Profiling.ps1') -Slot
        try {
            Invoke-Blender $Blender 'BuildScene.py' @('--jobs', $list, '--samples', $Samples, '--magic', $magic) 3600 |
                Where-Object { $_ -match '^(built|rendered)' } | Write-Output
        } finally {
            $slot.Dispose()
        }
    }
    foreach ($each in $views) {
        $paths = Get-ReferencePaths $each.name @(Get-ViewHours $each $asked)[0]
        Write-Output ('{0,-24} mask {1,-6} glass {2}' -f $each.name, (Test-Path $paths.Mask), (Test-Path $paths.Glass))
    }
    exit 0
}

# With -Restamp, the hashes of the scene as it is now for each chosen reference that is there, and no render.
if ($Restamp) {
    foreach ($each in $views) {
        foreach ($at in Get-ViewHours $each $asked) {
            $paths = Get-ReferencePaths $each.name $at
            if (-not (Test-Path $paths.Picture) -or -not $manifest.ContainsKey($paths.Name)) {
                Write-Output "missing    $($paths.Name)"
                continue
            }
            $manifest[$paths.Name] = [ordered]@{
                files = Get-FilesHash $each $at $Samples $size
                scene = Get-SceneHash $each $at $Samples $size
                pose  = $manifest[$paths.Name].pose
            }
            Write-Output "stamped    $($paths.Name)"
        }
    }
    Write-ReferenceManifest $manifest
    exit 0
}

# A reference that is current while its files changed, because nothing that reaches its view changed, gets the hash of
# the files as they are now, so that the next run tells it current with no run of Magic.
foreach ($each in $views) {
    foreach ($at in Get-ViewHours $each $asked) {
        $paths = Get-ReferencePaths $each.name $at
        if ($states[$paths.Name] -ne 'current') { continue }
        $files = Get-FilesHash $each $at $Samples $size
        if ((Test-Field $manifest[$paths.Name] 'files') -and $manifest[$paths.Name].files -eq $files) { continue }
        $manifest[$paths.Name] = [ordered]@{
            files = $files
            scene = Get-SceneHash $each $at $Samples $size
            pose  = $manifest[$paths.Name].pose
        }
    }
}
Write-ReferenceManifest $manifest

# What this run renders: the references that are missing or stale, or every one of them with -All.
$jobs = [Collections.Generic.List[object]]::new()
foreach ($each in $views) {
    foreach ($at in Get-ViewHours $each $asked) {
        $paths = Get-ReferencePaths $each.name $at
        $state = $states[$paths.Name]
        $withPasses = $Passes -or (Test-Path $paths.Passes)
        if ($Passes -and $state -eq 'current' -and -not (Test-Path $paths.Passes)) { $state = 'no passes' }
        if (-not $All -and $state -eq 'current') {
            Write-Output "current    $($paths.Name)"
            continue
        }
        $jobs.Add([pscustomobject]@{
            View  = $each
            Hour  = $at
            State = $state
            Paths = $paths
            Files = Get-FilesHash $each $at $Samples $size
            Scene = Get-SceneHash $each $at $Samples $size
            WithPasses = $withPasses
            # The pose poses Blender's camera and goes into the manifest, so that a test sets Magic's camera to
            # the pose of its own reference.
            Pose  = Get-ViewPose $each
        })
    }
}
if ($jobs.Count -eq 0) {
    Write-Output 'Every reference of the chosen views is current. Nothing was rendered.'
    exit 0
}

# One build of the scene renders every reference of its domain, which is most of the time of a run.
$started = Get-Date
foreach ($world in @($jobs | ForEach-Object { Get-ViewWorld $_.View } | Sort-Object -Unique)) {
    $here = @($jobs | Where-Object { (Get-ViewWorld $_.View) -eq $world })
    Write-Output ("Rendering $($here.Count) reference(s) of the domain $(Get-ViewDomain $here[0].View) of " +
        "$($here[0].View.project) at $($size -join ' x '), $Samples samples, from one build of the scene.")
    $list = Join-Path (Get-WorkRoot) 'UpdateReferences-jobs.json'
    # The masks of the sky and of the glass are of the view alone, because every hour of a view masks the same pixels,
    # so the first job of each view writes them and the others read them.
    $masked = @{}
    Write-JsonList $list @($here | ForEach-Object {
        $mask = if ($masked.ContainsKey($_.View.name)) { $null } else { $_.Paths.Mask }
        $glass = if ($mask) { $_.Paths.Glass } else { $null }
        $masked[$_.View.name] = $true
        # The preview that the docs show is written right after the render of its own job, so no second Blender run
        # opens the EXR again. The pose goes with the job, so that Blender poses the camera from the one pose that
        # the engine resolved, and finds no camera of its own.
        $passesFile = if ($_.WithPasses) { $_.Paths.Passes } else { $null }
        @{ view = $_.View.name; hour = $_.Hour; out = $_.Paths.Picture; mask = $mask; glass = $glass
            preview = $_.Paths.Preview; passes = $passesFile
            pose = [ordered]@{ position = $_.Pose.position; rotation = $_.Pose.rotation } }
    })
    New-Item -ItemType Directory -Force (Split-Path -Parent $here[0].Paths.Preview) | Out-Null
    # The picture, the mask and the preview of each job go before the render, so that a render that fails leaves no
    # older file behind for the next run to read as the new one.
    Remove-Item -Force -ErrorAction Ignore @($here | ForEach-Object {
        $_.Paths.Picture; $_.Paths.Mask; $_.Paths.Glass; $_.Paths.Preview; if ($_.WithPasses) { $_.Paths.Passes }
    })
    # Blender starts Magic for the light of each hour and for the component types, so the run holds a run slot, as
    # every script that runs Magic does, and waits for another branch's profiling turn first.
    & (Join-Path $scripts 'Profiling.ps1') -Wait
    $slot = & (Join-Path $scripts 'Profiling.ps1') -Slot
    try {
        Invoke-Blender $Blender 'BuildScene.py' @('--jobs', $list, '--samples', $Samples, '--magic', $magic) 14400 |
            Where-Object { $_ -match '^(built|rendered|rendering on|preview)' } | Write-Output
    } finally {
        $slot.Dispose()
    }
}

foreach ($job in $jobs) {
    if (-not (Test-Path $job.Paths.Picture)) { throw "Blender wrote no reference of $($job.Paths.Name)." }
    if ($job.WithPasses -and -not (Test-Path $job.Paths.Passes)) {
        throw "Blender wrote no passes of $($job.Paths.Name)."
    }
    $manifest[$job.Paths.Name] = [ordered]@{
        files = $job.Files
        scene = $job.Scene
        pose = [ordered]@{ position = $job.Pose.position; rotation = $job.Pose.rotation }
    }
}
Write-ReferenceManifest $manifest

Write-Output ''
Write-Output ('{0,-24} {1,-9} {2,10} {3,10} {4,10} {5,10}' -f 'reference', 'was', 'picture', 'mask', 'preview',
    'passes')
foreach ($job in $jobs) {
    $sizes = @($job.Paths.Picture, $job.Paths.Mask, $job.Paths.Preview, $job.Paths.Passes | ForEach-Object {
        if (Test-Path $_) { [string]::Format($script:Invariant, '{0:0.0} MB', (Get-Item $_).Length / 1MB) }
        else { '-' }
    })
    Write-Output ('{0,-24} {1,-9} {2,10} {3,10} {4,10} {5,10}' -f $job.Paths.Name, $job.State, $sizes[0], $sizes[1],
        $sizes[2], $sizes[3])
}
Write-Output ''
Write-Output ([string]::Format($script:Invariant,
    '{0} reference(s) rendered in {1:0} s, {2} already current. Commit tools/Reference.',
    $jobs.Count, ((Get-Date) - $started).TotalSeconds, ($states.Count - $jobs.Count)))
