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
                "(tools/Scripts/Validate.ps1 -Only Build): $($newest[$project.FullName].FullName) is newer than " +
                "$($built[0].FullName).")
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
