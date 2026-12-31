<#
.SYNOPSIS
Captures frames of a run of Magic with RenderDoc, and prints the path of the capture file.

.DESCRIPTION
Starts Magic through RenderDoc (Screenshot.ps1 -RenderDoc), waits for the world to load, sends the CLI lines of
-Commands, and runs `render-doc`. Give the lines that make the picture to capture, such as a `go-to`, a `set` and a
`wait`. The capture file goes to the Captures folder beside Magic. Read it with tools/Scripts/ReadCapture.ps1, or open
it in RenderDoc. Needs RenderDoc (renderdoc.org), which the user installs, a build, and a project that lists the
RenderDoc gem.

.PARAMETER Project
The project that runs.

.PARAMETER Commands
The CLI lines that run before the capture, in order.

.PARAMETER Frames
How many frames to capture.

.PARAMETER Size
The width and the height of the window.

.PARAMETER RenderDoc
The path of renderdoccmd.exe. The default install folder of RenderDoc when not given.

.PARAMETER Configuration
The build configuration whose Magic runs: Debug, Optimize or Release.

.EXAMPLE
tools/Scripts/Capture.ps1 -Commands 'go-to ReferenceView.CabinWall', 'set Day.Hour 12', 'wait 3s'
#>
[CmdletBinding()]
param(
    [string] $Project = 'samples/Samples.magic',
    [string[]] $Commands = @(),
    [ValidateRange(1, 10)]
    [int] $Frames = 1,
    [ValidateCount(2, 2)]
    [int[]] $Size = @(1600, 900),
    [string] $RenderDoc = 'C:\Program Files\RenderDoc\renderdoccmd.exe',
    [string] $Configuration = 'Debug'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'RunLib.ps1')

$lines = $Commands + @("render-doc --frames $Frames", 'wait 10s')
$output = & (Join-Path $PSScriptRoot 'Screenshot.ps1') -Configuration $Configuration -SettleFrames 0 -Seconds 600 `
    -AllowErrors -Size $Size -Project $Project -RenderDoc $RenderDoc -Commands $lines 6>&1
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
