<#
.SYNOPSIS
Reads a RenderDoc capture and prints what it holds: its actions, its textures, the history of one pixel, or what one
event reads and writes.

.DESCRIPTION
Runs tools/Reference/RenderDoc.py inside RenderDoc's own qrenderdoc.exe, which holds RenderDoc's Python module, so no
other install is needed. qrenderdoc shows its window for the few seconds that the script runs. Make a capture with
tools/Scripts/Capture.ps1.

.PARAMETER Capture
The .rdc file.

.PARAMETER Ask
actions, textures, pixel or event.

.PARAMETER X
The pixel's column, from the left, for pixel.

.PARAMETER Y
The pixel's row, from the top, for pixel.

.PARAMETER Event
The event id: for event, the event to read; for pixel, the last event of the history. The last event of the frame
when not given.

.PARAMETER Texture
For pixel, the name of the texture to read, as Final, or a part of the name that no other name holds. Ask textures
for the names. When more than one texture has the name, the script reads the one that the frame of the capture writes
and says which. The target of the frame's last action when not given.

.PARAMETER QRenderDoc
The path of qrenderdoc.exe. The default install folder of RenderDoc when not given.

.PARAMETER Seconds
The longest that qrenderdoc may take, in seconds. It is killed after that.

.EXAMPLE
tools/Scripts/ReadCapture.ps1 -Capture <file.rdc> -Ask actions

.EXAMPLE
tools/Scripts/ReadCapture.ps1 -Capture <file.rdc> -Ask pixel -X 800 -Y 450

.EXAMPLE
tools/Scripts/ReadCapture.ps1 -Capture <file.rdc> -Ask pixel -X 530 -Y 300 -Texture Metalness
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Capture,
    [ValidateSet('actions', 'textures', 'pixel', 'event')]
    [string] $Ask = 'actions',
    [int] $X = -1,
    [int] $Y = -1,
    [int] $Event = 0,
    [string] $Texture,
    [string] $QRenderDoc = 'C:\Program Files\RenderDoc\qrenderdoc.exe',
    [int] $Seconds = 300
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path $Capture)) { throw "No capture at $Capture." }
if (-not (Test-Path $QRenderDoc)) { throw "No qrenderdoc at $QRenderDoc. Install RenderDoc (renderdoc.org)." }
if ($Ask -eq 'pixel' -and ($X -lt 0 -or $Y -lt 0)) { throw 'pixel needs -X and -Y.' }
if ($Ask -eq 'event' -and $Event -le 0) { throw 'event needs -Event.' }

# Whether qrenderdoc loads a debugpy when it starts: its setting Python_DebugEnabled is on, which it is when the
# setting is not there, and it finds a debugpy in the setting Python_DebugPyDir or in VS Code's extensions. RenderDoc
# 1.47 then can crash at start, before it opens the capture (docs/DEBUGGING.md, "When RenderDoc crashes").
function Test-PythonDebugging {
    $file = Join-Path $env:APPDATA 'qrenderdoc\UI.config'
    $config = if (Test-Path $file) { Get-Content -Raw $file | ConvertFrom-Json } else { [pscustomobject] @{} }
    $names = @($config.PSObject.Properties | ForEach-Object Name)
    if ($names -contains 'Python_DebugEnabled' -and -not $config.Python_DebugEnabled) { return $false }
    if ($names -contains 'Python_DebugPyDir' -and $config.Python_DebugPyDir -and
        (Test-Path (Join-Path $config.Python_DebugPyDir '__init__.py'))) { return $true }
    $extensions = Join-Path $HOME '.vscode\extensions'
    return @(Get-ChildItem $extensions -Directory -Filter 'ms-python.debugpy*' -ErrorAction SilentlyContinue |
        Where-Object { Test-Path (Join-Path $_.FullName 'bundled\libs') }).Count -gt 0
}

# Closes the crash handlers and crash reports that started since a try began. After a crash, the report can open
# some seconds after the crashed qrenderdoc ended, so it looks again for that long.
function Close-CrashProcess([datetime] $Since, [bool] $Crashed) {
    $until = (Get-Date).AddSeconds($(if ($Crashed) { 15 } else { 0 }))
    do {
        # The crash handler of RenderDoc and the crash report that it opens in a new qrenderdoc, which waits for a
        # person.
        Get-CimInstance Win32_Process -Filter "Name='qrenderdoc.exe' or Name='renderdoccmd.exe'" |
            Where-Object { $_.CreationDate -ge $Since -and $_.CommandLine -match '--crash|crashhandle' } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        if ((Get-Date) -lt $until) { Start-Sleep -Milliseconds 500 }
    } while ((Get-Date) -lt $until)
}

if (Test-PythonDebugging) {
    Write-Warning ('RenderDoc loads debugpy at start, and then can crash before it opens the capture. Turn off ' +
        'Tools > Settings > Python > "Enable python debugging" in RenderDoc (docs/DEBUGGING.md, "When RenderDoc crashes").')
}

$work = Join-Path ([IO.Path]::GetTempPath()) "ReadCapture-$([guid]::NewGuid())"
New-Item -ItemType Directory $work | Out-Null
try {
    $request = Join-Path $work 'request.json'
    $out = Join-Path $work 'out.txt'
    # RenderDoc.py writes the reason here, and not $out, when the read fails.
    $failed = "$out.failed"
    $asked = [ordered]@{ capture = (Resolve-Path $Capture).Path; out = $out; ask = $Ask; x = $X; y = $Y
        event = $Event; texture = $Texture }
    [IO.File]::WriteAllText($request, ($asked | ConvertTo-Json))
    $env:MAGIC_RENDERDOC_REQUEST = $request
    $script = Join-Path (Join-Path (Split-Path -Parent $PSScriptRoot) 'Reference') 'RenderDoc.py'
    # qrenderdoc can crash, at start or in the replay. RenderDoc then opens its crash report in a new qrenderdoc,
    # which waits for a person: the read closes it, with RenderDoc's crash handler, and tries again.
    for ($try = 1; $try -le 3 -and -not (Test-Path $out) -and -not (Test-Path $failed); $try++) {
        $started = Get-Date
        $process = Start-Process -FilePath $QRenderDoc -ArgumentList @('--ui-python', "`"$script`"") -PassThru
        # Windows PowerShell gives the exit code only of a process whose handle it read while the process ran.
        $null = $process.Handle
        if (-not $process.WaitForExit($Seconds * 1000)) {
            $process.Kill()
            Close-CrashProcess $started $false
            throw "qrenderdoc was still going after $Seconds s, so it was killed."
        }
        # RenderDoc.py ends qrenderdoc with the exit code 0, and a crash ends it with another.
        $crashed = $process.ExitCode -ne 0
        Close-CrashProcess $started $crashed
        if ($crashed -and -not (Test-Path $out) -and -not (Test-Path $failed)) {
            Write-Warning "qrenderdoc crashed on try $try."
        }
    }
    if (Test-Path $failed) { throw "The read of $Capture failed. $((Get-Content -Raw $failed).Trim())" }
    if (-not (Test-Path $out)) {
        throw ('qrenderdoc wrote nothing in 3 tries: read its log in %TEMP%\RenderDoc and its crash reports in ' +
            '%TEMP%\RenderDoc\dumps.')
    }
    Get-Content $out
}
finally {
    Remove-Item Env:\MAGIC_RENDERDOC_REQUEST -ErrorAction SilentlyContinue
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
