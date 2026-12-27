<#
.SYNOPSIS
Runs a project with a window until its world has loaded, takes a screenshot with the CLI, and prints the image's
path; with -Domains, then opens each of them in turn and takes one of each.

.DESCRIPTION
Magic runs with --fail-on-error, with --name for -Name, and with these CLI lines piped in: wait loaded and wait drawn, which hold until the world has loaded and its
first frame is drawn, however long its shaders take to compile, a wait of -SettleFrames frames for what fades in to settle, any -Commands, a short wait for them, then
screenshot, which holds until its file is written; then, for each of -Domains, open, which holds until that domain has replaced
the world, the same waits, and screenshot; then exit. The log is shown as it comes; the script's only output is the
screenshots' paths, one a line in the order they were taken, then the window's captures with -Window, so a caller can
keep them: $png = tools/Scripts/Screenshot.ps1. What a line of -Commands gives back that is no screenshot, such as the
JSON of a query, is shown after the log and is not in the output. Open each image and look at it: a screenshot that
was taken is not one that shows the change working. The run fails when Magic exits non-zero, when a world never
finished loading within its -Seconds, or when a screenshot is missing. Needs a display and a GPU, and a build
(tools/Scripts/Validate.ps1 -Only Build). Runs from any current directory.

.PARAMETER Configuration
The build configuration whose Magic runs: Debug, Optimize or Release.

.PARAMETER SettleFrames
How many frames are drawn after a world has loaded before its screenshot, for what fades in, streams in or gathers
light to settle. Frames, not seconds: a GPU that other runs share draws fewer frames in a second. The 120 frames are
several times the longest history of a gem (14 to 18 frames) and of a light change (15 to 31). -Seconds is the time
limit.

.PARAMETER WindowSeconds
With -Window, how many seconds the run waits after each screenshot of its own, so that the window still shows the
picture when the script captures it. 10 when not given.

.PARAMETER Seconds
The longest the run may last for each world it loads, in seconds: a ceiling, not a wait. A run that has not loaded
its worlds by then fails.

.PARAMETER Project
The project to run: a .magic file or the folder holding one, relative to the repository root.

.PARAMETER Commands
CLI lines sent after the world has loaded and settled, before the first screenshot, such as one changing a
setting. `help` in a run lists them.

.PARAMETER Domains
Domains to open after the first screenshot, each by its asset path, a screenshot taken of each once it has settled.

.PARAMETER Name
The name the window shows in its title bar, so a person can tell whose run it is: the branch checked out where the
script is, which is the agent session's name; on a detached HEAD, the worktree's folder name and the short commit.
An empty name stops the run with an error.

.PARAMETER Display
The display that the window opens on, by its place in SDL's list of displays, where the main display is first. The
default, 1, is the display after the main one, so that the run does not cover the user's work. With one display, the
window opens on the main one.

.PARAMETER Size
The width and the height of the window in pixels, which is the size of every screenshot of the run. When not given, the
window opens the way the project's settings say. The size reaches the window only at the launch, so no CLI line
can change it.

.PARAMETER Configure
More settings that the run starts with, as `Category.Member=value`, such as `Rendering.Validation.Sync=true`. Magic
gets them with `--configure`, after the window's own.

.PARAMETER RenderDoc
The path of RenderDoc's renderdoccmd. Magic starts through it, so that the CLI command `render-doc` of the
RenderDoc gem writes a capture file. Windows only.

.PARAMETER AllowErrors
Runs Magic without --fail-on-error, so a run that logs errors still takes its screenshots. The error lines of the log
are shown again before the paths.

.PARAMETER Window
Also captures the window's client area each time a screenshot is written, as the screenshot's path with -window before
.png. The capture shows what is drawn onto the window after the scene, such as a failure's banner and the debug UI,
and whatever covers the window on the screen. Needs Windows; elsewhere the script stops at once.

.EXAMPLE
tools/Scripts/Screenshot.ps1

.EXAMPLE
tools/Scripts/Screenshot.ps1 -Commands 'set Debug.Views.Shown DeferredRendering.Normal'

.EXAMPLE
tools/Scripts/Screenshot.ps1 -Project samples/Samples.magic

.EXAMPLE
tools/Scripts/Screenshot.ps1 -AllowErrors -Window
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Optimize', 'Release')]
    [string] $Configuration = 'Debug',
    [ValidateRange(0, [int]::MaxValue)]
    [int] $SettleFrames = 120,
    [ValidateRange(1, [int]::MaxValue)]
    [int] $WindowSeconds = 10,
    [ValidateRange(1, [int]::MaxValue)]
    [int] $Seconds = 600,
    [string] $Project = 'samples/Samples.magic',
    [string[]] $Commands = @(),
    [string[]] $Domains = @(),
    [string] $Name,
    [ValidateRange(0, [int]::MaxValue)]
    [int] $Display = 1,
    [ValidateCount(2, 2)]
    [int[]] $Size,
    [string[]] $Configure = @(),
    [string] $RenderDoc,
    [switch] $AllowErrors,
    [switch] $Window
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# A native command's exit code is read below, never thrown (PowerShell 7.4 would otherwise throw on it).
$PSNativeCommandUseErrorActionPreference = $false

. (Join-Path $PSScriptRoot 'RunLib.ps1')
Set-ValidationLayerPath

if ($Window -and [System.Environment]::OSVersion.Platform -ne 'Win32NT') {
    Write-Host 'The capture of the window needs Windows: run without -Window.'
    exit 1
}

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
# Another branch's profiling turn must not be disturbed: wait for it to end.
& (Join-Path $PSScriptRoot 'Profiling.ps1') -Wait
if (-not $PSBoundParameters.ContainsKey('Name')) { $Name = Get-RunName $root }
Assert-RunName $Name
# This script does not build, so a run of a build older than its C# would draw what no commit draws.
Assert-BuildCurrent $Configuration
$magic = Get-MagicPath $Configuration
$projectPath = Resolve-ProjectFile $Project $root
Set-CrashDump $magic

# The screenshot line ends when its file is written, so the line after it can follow at once. Only the capture of the
# window needs time: the window must still show the picture when the script captures it.
$shot = @('screenshot') + $(if ($Window) { @("wait ${WindowSeconds}s") } else { @() })
$lines = @('wait loaded', 'wait drawn', "wait $SettleFrames") + $Commands + @('wait 60') + $shot
foreach ($domain in $Domains) {
    $lines += @("open $domain", "wait $SettleFrames") + $shot
}
$lines += 'exit'
$arguments = @('open', "`"$projectPath`"")
if (-not $AllowErrors) { $arguments += '--fail-on-error' }
# The window shows whose run it is from the moment it opens.
$arguments += @('--name', "`"$Name`"")
$Display = Limit-Display $Display
# The window opens on -Display, behind the window that has the focus, so that it does not interrupt the user's work.
# SDL reads the hint from the environment, and Magic inherits it. The mode and the size reach the window only as it is
# made, so they are given here and not by a CLI line.
$arguments += @('--configure', "Window.Display=$Display")
if ($Size) { $arguments += @('Window.Mode=Windowed', "`"Window.WindowedSize=$($Size[0]) $($Size[1])`"") }
elseif (-not ($Configure -match '^Window\.Mode=')) { $arguments += 'Window.Mode=Maximized' }
$arguments += @($Configure | ForEach-Object { "`"$_`"" })
$env:SDL_WINDOW_ACTIVATE_WHEN_SHOWN = '0'

if ($Window) {
    Add-Type -AssemblyName System.Drawing
    # The client area of a window in screen pixels, as x, y, width and height, read by a process that sees the
    # screen's real pixels, not pixels scaled for the display's scale setting.
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class ClientArea
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Corner { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr window, out Box box);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr window, ref Corner corner);

    public static int[] Of(IntPtr window)
    {
        SetProcessDPIAware();
        Box box;
        GetClientRect(window, out box);
        Corner corner = new Corner();
        ClientToScreen(window, ref corner);
        return new[] { corner.X, corner.Y, box.Right, box.Bottom };
    }
}
'@
}

# Copies what the screen shows of the window of $Process to the PNG at $Path.
function Save-Window([System.Diagnostics.Process] $Process, [string] $Path) {
    $Process.Refresh()
    $area = [ClientArea]::Of($Process.MainWindowHandle)
    $bitmap = New-Object System.Drawing.Bitmap $area[2], $area[3]
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($area[0], $area[1], 0, 0, $bitmap.Size)
        $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

# Magic runs with its CLI lines, its results and its log in files, so a run still going after its ceiling can be
# killed. The log is shown as it comes. The results are what each CLI line gave back: a screenshot's path, or the
# JSON of a query of -Commands. The paths are read once the run ends, and with -Window as they come, to capture the
# window while it still shows what the screenshot shows.
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("Screenshot-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $work | Out-Null
$input_ = Join-Path $work 'lines.txt'
$results = Join-Path $work 'results.txt'
$log = Join-Path $work 'log.txt'
[System.IO.File]::WriteAllLines($input_, [string[]]$lines)
# Only a few runs of Magic go at the same time, from all sessions: wait for a free slot, and hold it for the run.
$slot = & (Join-Path $PSScriptRoot 'Profiling.ps1') -Slot
$process = $null
try {
    # Through RenderDoc, renderdoccmd starts Magic with RenderDoc in it and waits for it, with the same CLI lines.
    $program = $magic
    if ($RenderDoc) {
        if (-not (Test-Path $RenderDoc)) { throw "No renderdoccmd at $RenderDoc. Install RenderDoc (renderdoc.org)." }
        $arguments = @('capture', '--wait-for-exit', "`"$magic`"") + $arguments
        $program = $RenderDoc
    }
    $process = Start-Process -FilePath $program -ArgumentList $arguments -NoNewWindow -PassThru `
        -RedirectStandardInput $input_ -RedirectStandardOutput $results -RedirectStandardError $log
    # Holding the handle is what keeps the exit code readable once the process has ended.
    $null = $process.Handle
    $ceiling = [System.Diagnostics.Stopwatch]::StartNew()
    $shown = 0
    $captured = @()
    do {
        $hasEnded = $process.WaitForExit(1000)
        if (Test-Path $log) {
            $text = @(Get-Content $log -ErrorAction SilentlyContinue)
            for (; $shown -lt $text.Count; $shown++) { Write-Host $text[$shown] }
        }
        if ($Window -and -not $hasEnded) {
            $taken = @(Select-ScreenshotPath @(Get-Content $results -ErrorAction SilentlyContinue) $magic)
            while ($captured.Count -lt $taken.Count) {
                $capture = $taken[$captured.Count] -replace '\.(png|pfm)$', '-window.png'
                Save-Window $process $capture
                $captured += $capture
            }
        }
        if (-not $hasEnded -and $ceiling.Elapsed.TotalSeconds -gt $Seconds * (1 + $Domains.Count)) {
            Stop-Run $process
            Write-Host "FAILED: Magic was still going after $($Seconds * (1 + $Domains.Count)) s, so it was killed."
            exit 1
        }
    } until ($hasEnded)
    $code = $process.ExitCode
    $text = @(Get-Content $log -ErrorAction SilentlyContinue)
    for (; $shown -lt $text.Count; $shown++) { Write-Host $text[$shown] }
    Write-NativeCrash $magic $process $code $text
    $given = @(Get-Content $results -ErrorAction SilentlyContinue)
    $found = @(Select-ScreenshotPath $given $magic)
    # What a CLI line gave back that is no screenshot shows with the log, so the output holds only the paths.
    foreach ($line in $given) { if ($found -notcontains $line.Trim()) { Write-Host $line } }
    $errors = @($text | Where-Object { $_ -match '\[Error\]' })
} finally {
    # A failure of the script after the run started must not leave the run alive.
    if ($process) { Stop-Run $process }
    $slot.Dispose()
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

if ($code -ne 0) {
    Write-Host "FAILED: Magic exited $code"
    exit $code
}
if ($found.Count -lt 1 + $Domains.Count) {
    Write-Host "FAILED: a world never finished loading within $Seconds s, so not every screenshot was taken."
    exit 1
}
if ($Window -and $captured.Count -lt $found.Count) {
    Write-Host 'FAILED: the run ended before the window was captured for each screenshot.'
    exit 1
}
foreach ($path in $found + $captured) {
    if (-not (Test-Path $path)) {
        Write-Host "FAILED: the results name $path but there is no such file."
        exit 1
    }
}
foreach ($line in $errors) { Write-Host $line }
foreach ($path in $found + $captured) { Write-Output $path }
