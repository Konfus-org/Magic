<#
.SYNOPSIS
What the scripts that run Magic share.

.DESCRIPTION
Dot-source it from a script in this folder:

    . (Join-Path $PSScriptRoot 'RunLib.ps1')
#>

# The Magic that a configuration's build made: the program under Build/bin, with the .exe that Windows builds when it
# is there. This is the one place that names it. Nothing here builds it, so a script that runs it checks that it is
# there (Test-Path).
function Get-MagicPath([string] $Configuration = 'Debug') {
    $root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $magic = Join-Path (Join-Path (Join-Path (Join-Path $root 'Build') 'bin') $Configuration) 'Magic'
    if (Test-Path "$magic.exe") { return "$magic.exe" }
    return $magic
}

# Stops when a configuration's build is older than the C# that it is built from: a .cs or .csproj file under src that
# is newer than the newest assembly that its project's last build wrote under Build/obj. A run of such a build mixes
# old code with the shaders of the sources, which compile when Magic runs, so it can draw a picture that no commit
# draws. A project that was never built is left out.
function Assert-BuildCurrent([string] $Configuration = 'Debug') {
    $root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $objRoot = Join-Path (Join-Path (Join-Path $root 'Build') 'obj') $Configuration
    $projects = @(Get-ChildItem (Join-Path $root 'src') -Recurse -Filter '*.csproj' |
        Sort-Object { $_.DirectoryName.Length } -Descending)
    $newest = @{}
    foreach ($file in Get-ChildItem (Join-Path $root 'src') -Recurse -File -Include '*.cs', '*.csproj') {
        # The project of a file is the one whose folder holds it most closely.
        $owner = $projects | Where-Object { $file.FullName.StartsWith($_.DirectoryName + [IO.Path]::DirectorySeparatorChar) } |
            Select-Object -First 1
        if (-not $owner) { continue }
        if (-not $newest.ContainsKey($owner.FullName) -or $file.LastWriteTimeUtc -gt $newest[$owner.FullName].LastWriteTimeUtc) {
            $newest[$owner.FullName] = $file
        }
    }
    foreach ($project in $projects) {
        if (-not $newest.ContainsKey($project.FullName)) { continue }
        $obj = Join-Path $objRoot $project.BaseName
        $built = @(Get-ChildItem $obj -Filter '*.dll' -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTimeUtc -Descending)
        if ($built.Count -eq 0) { continue }
        if ($newest[$project.FullName].LastWriteTimeUtc -gt $built[0].LastWriteTimeUtc) {
            throw ("VisualTests: the build is older than the sources, run Build first " +
                "(tools/Scripts/Validate.ps1 -Only Build -Configuration $Configuration): " +
                "$($newest[$project.FullName].FullName) is newer than $($built[0].FullName).")
        }
    }
}

# Points the Vulkan loader at the validation layer of the newest SDK under C:\VulkanSDK when the loader would find
# none: no VK_ADD_LAYER_PATH is set, and no SDK registered its layer in the registry, as an SDK unpacked by hand
# does not. Without the layer a run with Debug.IsValidationOn or Debug.IsSyncValidationOn validates nothing. Windows only.
function Set-ValidationLayerPath {
    if ([System.Environment]::OSVersion.Platform -ne 'Win32NT' -or $env:VK_ADD_LAYER_PATH) { return }
    $manifest = 'VkLayer_khronos_validation.json'
    foreach ($hive in 'HKLM:', 'HKCU:') {
        $key = Get-Item "$hive\SOFTWARE\Khronos\Vulkan\ExplicitLayers" -ErrorAction SilentlyContinue
        if ($key -and @($key.Property | Where-Object { $_ -like "*$manifest" -and (Test-Path $_) }).Count -gt 0) {
            return
        }
    }
    $bin = Get-ChildItem 'C:\VulkanSDK' -Directory -ErrorAction SilentlyContinue |
        Sort-Object { [version] ($_.Name -replace '[^0-9.]', '') } -Descending |
        ForEach-Object { Join-Path $_.FullName 'Bin' } |
        Where-Object { Test-Path (Join-Path $_ $manifest) } | Select-Object -First 1
    if ($bin) { $env:VK_ADD_LAYER_PATH = $bin }
}

# The screenshots that a run of the Magic at $Magic took, in the order of $Lines, which are the lines that the run
# printed. A run prints what each console command gives back, so a line is a screenshot only when it is the path that
# the `screenshot` command makes: the Screenshots folder beside Magic, a name of the date and the time, and .png, or
# .pfm with --hdr. Each other line is left out, such as the JSON of a `query` or a line of the log.
function Select-ScreenshotPath([string[]] $Lines, [string] $Magic) {
    $folder = (Join-Path (Split-Path -Parent $Magic) 'Screenshots').Replace('\', '/')
    $pattern = '^' + [regex]::Escape($folder) + '/\d{8}-\d{6}-\d{7}\.(png|pfm)$'
    return @($Lines | ForEach-Object { "$_".Trim() } | Where-Object { $_.Replace('\', '/') -match $pattern })
}

# Ends a run that is still going, with each process that it started, such as the Magic that renderdoccmd starts.
function Stop-Run([System.Diagnostics.Process] $Process) {
    if ($Process.HasExited) { return }
    if ([System.Environment]::OSVersion.Platform -eq 'Win32NT') {
        # cmd holds the output of taskkill, because PowerShell 5.1 throws on a native error line that it redirects.
        & cmd /c "taskkill /T /F /PID $($Process.Id) >nul 2>&1"
    } else {
        $Process.Kill($true)
    }
    $null = $Process.WaitForExit(10000)
}

# Starts a PowerShell script file in a process of its own, and returns the run for Wait-ScriptFile. $Log keeps the
# lines that the script prints. Runs can go at the same time.
function Start-ScriptFile([string] $Script, [string] $Log) {
    $failed = "$Log.errors"
    $process = Start-Process powershell -NoNewWindow -PassThru -RedirectStandardOutput $Log `
        -RedirectStandardError $failed `
        -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$Script`"")
    # Touching the handle keeps the times and the exit code of the process, which Windows otherwise lets go as the
    # process ends.
    $null = $process.Handle
    return [pscustomobject]@{ Process = $process; Log = $Log; Failed = $failed }
}

# Waits for a run of Start-ScriptFile, and returns the lines that it printed, with its errors after them. A failure or
# a stop of the caller ends the script with each process that it started, such as the Magic of a Screenshot.ps1.
function Wait-ScriptFile([object] $Run) {
    try {
        # The wait is in short parts, so that a stop of the caller reaches the finally at once.
        while (-not $Run.Process.WaitForExit(1000)) { }
    } finally {
        Stop-Run $Run.Process
    }
    # A program writes to a file in the encoding of the console, which is not the one that Get-Content reads.
    $encoding = [Console]::OutputEncoding
    $errors = [IO.File]::ReadAllText($Run.Failed, $encoding)
    Remove-Item $Run.Failed -ErrorAction SilentlyContinue
    if ($errors) { [IO.File]::AppendAllText($Run.Log, $errors, $encoding) }
    return [IO.File]::ReadAllLines($Run.Log, $encoding)
}

# The .magic file of a project: -Project as given, or the one .magic file in it when it is a folder. Relative paths
# start at the repository root.
function Resolve-ProjectFile([string] $Project, [string] $Root) {
    $path = if ([System.IO.Path]::IsPathRooted($Project)) { $Project } else { Join-Path $Root $Project }
    if (-not (Test-Path -LiteralPath $path -PathType Container)) { return $path }
    $files = @(Get-ChildItem -LiteralPath $path -Filter '*.magic' -File)
    if ($files.Count -ne 1) { throw "The folder $path must hold one .magic file, and it holds $($files.Count)." }
    return $files[0].FullName
}

# The name that a window shows in its title bar, so a person can tell whose run it is: the branch checked out in the
# repository, or, on a detached HEAD, the worktree's folder name and the short commit, as "name @ ae111ef6".
function Get-RunName([string] $Root) {
    $branch = git -C $Root branch --show-current
    if ($branch) { return $branch }
    $commit = git -C $Root rev-parse --short=8 HEAD
    return "$(Split-Path -Leaf $Root) @ $commit"
}

# Stops the run when the window's name is empty: a window with no name does not show whose run it is, so Magic does
# not open.
function Assert-RunName([string] $Name) {
    if ([string]::IsNullOrWhiteSpace($Name)) {
        throw 'The window has no name, so the run stops before Magic opens. Give -Name, or run in a git checkout.'
    }
}

# The display that the window opens on: -Display held to the displays this machine has. A display that it does not
# have makes the engine warn and open the window on the main one anyway.
function Limit-Display([int] $Display) {
    if ([Environment]::OSVersion.Platform -ne 'Win32NT') { return $Display }
    $displays = @(Get-CimInstance -Namespace 'root/wmi' -ClassName 'WmiMonitorBasicDisplayParams' -ErrorAction Ignore)
    return [Math]::Min($Display, [Math]::Max($displays.Count - 1, 0))
}
