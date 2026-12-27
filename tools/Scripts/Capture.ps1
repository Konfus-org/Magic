<#
.SYNOPSIS
Captures one frame of a reference view at an hour with RenderDoc, and prints the path of the capture file.

.DESCRIPTION
Starts Magic through RenderDoc (Screenshot.ps1 -RenderDoc), opens the view's domain when it is not the one that the
project opens first, stops the player's own turn, puts the camera at the view's entity with the `go-to` CLI
command, holds the day at the hour, waits for the picture to settle and runs `render-doc`. The capture file goes to
the Captures folder beside Magic. Read it with tools/Scripts/ReadCapture.ps1, or open it in RenderDoc. Needs RenderDoc
(renderdoc.org), which the user installs, a build, and a project that lists the RenderDoc gem.

.PARAMETER View
The reference view, as cabin-wall.

.PARAMETER Hour
The hour that the day is held at.

.PARAMETER Frames
How many frames to capture.

.PARAMETER RenderDoc
The path of renderdoccmd.exe. The default install folder of RenderDoc when not given.

.PARAMETER Configuration
The build configuration whose Magic runs: Debug, Optimize or Release.

.EXAMPLE
tools/Scripts/Capture.ps1 -View cabin-wall -Hour 12
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $View,
    [double] $Hour = 12,
    [ValidateRange(1, 10)]
    [int] $Frames = 1,
    [string] $RenderDoc = 'C:\Program Files\RenderDoc\renderdoccmd.exe',
    [string] $Configuration = 'Debug'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'ReferenceLib.ps1')
. (Join-Path $PSScriptRoot 'CaptureLib.ps1')
. (Join-Path $PSScriptRoot 'RunLib.ps1')

$settings = Read-Json (Join-Path $PSScriptRoot 'VisualTests.json')
$viewJson = Get-ReferenceViews @($View)
$project = $viewJson.project
# A view's own field of view, else the one of every view, as the visual tests pose it.
$fieldOfView = if (Test-Field $viewJson 'fieldOfView') { $viewJson.fieldOfView } else { $settings.fieldOfView }
# `open` returns before the domain is in, so the commands wait for it to load and to draw.
$opens = @(Get-OpenCommands $project (Get-ViewDomain $viewJson))
if ($opens.Count -gt 0) { $opens += 'wait drawn' }
$commands = $opens + @(
    (Get-MoveCommand $settings.scene 0 0),
    "go-to $($viewJson.entity)",
    "set player.camera.fov $(Format-Number $fieldOfView)",
    "set Day.Hour $(Format-Number $Hour)",
    "wait $($settings.waitFrames.settle)",
    "wait $(Format-Number $settings.waitSeconds.settle)s",
    "render-doc --frames $Frames",
    'wait 10s'
)
$output = & (Join-Path $PSScriptRoot 'Screenshot.ps1') -Configuration $Configuration -SettleFrames 0 -Seconds 600 `
    -AllowErrors -Size $settings.picture.width, $settings.picture.height -Project $project -RenderDoc $RenderDoc `
    -Commands $commands 6>&1
# Screenshot.ps1 ends each run with a screen picture, which a capture does not need.
Select-ScreenshotPath @($output | ForEach-Object { "$_" }) (Get-MagicPath $Configuration) |
    Remove-Item -Force -ErrorAction SilentlyContinue
$written = @($output | ForEach-Object { "$_" } | Where-Object { $_ -match 'RenderDoc wrote the capture' })
if ($written.Count -eq 0) {
    $output | ForEach-Object { "$_" } | Where-Object { $_ -match 'RenderDoc|Error' } | Write-Output
    throw 'RenderDoc wrote no capture: see the lines above.'
}
# The line of the log ends with the place in the code that wrote it, in brackets, after the path.
$written | ForEach-Object { if ($_ -match 'RenderDoc wrote the capture (.+\.rdc) \(') { Write-Output $Matches[1] } }
