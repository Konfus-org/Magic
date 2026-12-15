<#
.SYNOPSIS
The parts that UpdateReferences.ps1, VisualTests.ps1 and JudgeVisualTests.ps1 share: the views and their camera poses, a
run of Blender, the stored Cycles reference of a view and an hour, and the readers and writers of the tools' own JSON.

.DESCRIPTION
Dot-source it from a script in this folder:

    . (Join-Path $PSScriptRoot 'ReferenceLib.ps1')

tools/Reference/References holds one reference of each view and hour, with the manifest that says what each one was
rendered from. UpdateReferences.ps1 writes them; every other script reads them.
#>

# Stop-Run, which ends a run of Blender with each process that it started.
. (Join-Path $PSScriptRoot 'RunLib.ps1')

# The entities that mark a reference view's camera carry this tag.
$script:ViewTag = 'render-reference'

# The project file hashes that Get-ProjectHash has read, which is the slow part of a reference's hash.
$script:ProjectHashes = @{}

# The poses that Get-TaggedPoses has asked Magic for, by project and domain: one headless run of Magic a domain a run.
$script:TaggedPoses = @{}

# The name of the domain that each project opens first, which Get-EntryDomain has read.
$script:EntryDomains = @{}

# The build that the headless runs of Magic use. VisualTests.ps1 sets it to its -Configuration.
$script:RunConfiguration = 'Debug'

# The scenes that Get-PlacedScene has asked Magic for, by project and domain: one headless run of Magic a domain a run.
$script:PlacedScenes = @{}

# The file of each digest that Get-PlacedSceneFile has found or made, by project and domain.
$script:PlacedSceneFiles = @{}

# What of its scene reaches each view, by its project, domain, camera and reach (Get-ReachText).
$script:ReachTexts = @{}

# The hash of each file that a scene's hash has read, by its full path.
$script:FileHashes = @{}

# Metres around a view's camera that its picture can depend on, for a view that states no reach of its own. A bounce of
# Cycles' light, a shadow and a reflection reach past the frustum, so it is far wider than what the camera sees.
$script:DefaultReach = 1000

$script:Invariant = [Globalization.CultureInfo]::InvariantCulture

# The repository's root, from this script's folder.
function Get-RepositoryRoot { return Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }

# A temp folder of this worktree alone, so that two worktrees that run the same script at the same time never write or
# remove the same file. Its name holds a hash of the repository root's path.
function Get-WorkRoot([string] $Root = (Get-RepositoryRoot)) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($Root.TrimEnd([char[]] '\/').ToLowerInvariant())
    $digest = [Security.Cryptography.SHA256]::Create().ComputeHash($bytes)
    $hash = [BitConverter]::ToString($digest).Replace('-', '').Substring(0, 12)
    $path = Join-Path ([IO.Path]::GetTempPath()) "Magic-$hash"
    New-Item -ItemType Directory -Force $path | Out-Null
    return $path
}

# A number written the way every tool of this folder reads it, whatever the shell's language is.
function Format-Number([double] $Value) { return [string]::Format($script:Invariant, '{0}', $Value) }

# Whether a JSON object read by ConvertFrom-Json holds a field at all. A field that holds the default of its type is
# not in the JSON that Magic writes, so this is how a missing value is told from a value of zero.
function Test-Field($Object, [string] $Name) { return $Object.PSObject.Properties.Name -contains $Name }

# Reads one of the tools' own JSON files, which hold no comments.
function Read-Json([string] $Path) { return Get-Content -Raw $Path | ConvertFrom-Json }

# Writes $Value as JSON with the line endings that git keeps, not the shell's, because these files are committed or
# read again by another run.
function Write-Json([string] $Path, $Value, [int] $Depth = 8) {
    New-Item -ItemType Directory -Force (Split-Path -Parent $Path) | Out-Null
    [IO.File]::WriteAllText($Path, (($Value | ConvertTo-Json -Depth $Depth) -replace "`r`n", "`n") + "`n")
}

# Writes $Items as a JSON array. ConvertTo-Json of one object alone is no array in Windows PowerShell, so each object
# is written on its own and the brackets are put around them.
function Write-JsonList([string] $Path, $Items, [int] $Depth = 8) {
    $each = @($Items | ForEach-Object { $_ | ConvertTo-Json -Depth $Depth -Compress })
    [IO.File]::WriteAllText($Path, '[' + ($each -join ',') + "]`n")
}

# The path of blender.exe, which every script of this folder takes as -Blender.
function Get-BlenderPath([string] $Blender) {
    if (-not $Blender) { $Blender = 'C:/Program Files (x86)/Steam/steamapps/common/Blender/blender.exe' }
    if (-not (Test-Path $Blender)) { throw "No Blender at ${Blender}: give its path with -Blender." }
    return $Blender
}

# The folder of the stored references, which is made when it is not there.
function Get-ReferenceFolder {
    $folder = Join-Path (Join-Path (Split-Path -Parent $PSScriptRoot) 'Reference') 'References'
    New-Item -ItemType Directory -Force $folder | Out-Null
    return $folder
}

# Every path of one view and hour: the name they are known by, the stored reference, its masks of the sky and of the
# glass, its Cycles passes, the preview picture, and with -Under the folder of a run that keeps its frames and its
# pictures. Each mask is of the view alone, because every hour of a view masks the same pixels.
function Get-ReferencePaths([string] $View, [double] $At, [string] $Under, [int] $Run = 1) {
    $reference = Join-Path (Split-Path -Parent $PSScriptRoot) 'Reference'
    $name = "$View-$At"
    return @{
        Name     = $name
        Picture  = Join-Path (Get-ReferenceFolder) "$name.exr"
        Mask     = Join-Path (Get-ReferenceFolder) "$View-mask.png"
        Glass    = Join-Path (Get-ReferenceFolder) "$View-glass.png"
        Passes   = Join-Path (Get-ReferenceFolder) "$name-passes.exr"
        Preview  = Join-Path (Join-Path $reference 'Previews') "$name-cycles.jpg"
        Out      = if ($Under) { Join-Path $Under "$name$(if ($Run -gt 1) { "-run$Run" })" } else { $null }
    }
}

# The limit of a row as the least and the most it may be, with the text that the table prints, or nothing when
# VisualTests.json holds no limit under the key.
function Get-LimitRange($Limits, [string] $Key) {
    if (-not $Key -or -not (Test-Field $Limits $Key)) { return $null }
    $range = $Limits.$Key
    $least = if (Test-Field $range 'min') { [double] $range.min } else { [double]::NegativeInfinity }
    $most = if (Test-Field $range 'max') { [double] $range.max } else { [double]::PositiveInfinity }
    $text = if ($least -eq [double]::NegativeInfinity) { "at most $most" }
        elseif ($most -eq [double]::PositiveInfinity) { "at least $least" }
        else { "$least to $most" }
    return @{ Least = $least; Most = $most; Text = $text }
}

# How far a value lies outside its limit, which is 0 while it passes. A verdict against a control is the change in it.
# The floor is written 0.0, because Windows PowerShell gives [Math]::Max a whole number of two the integer overload,
# which would cut every distance under one to zero.
function Get-Outside([double] $Value, $Range) {
    if ($null -eq $Range) { return 0.0 }
    return [Math]::Max(0.0, [Math]::Max($Range.Least - $Value, $Value - $Range.Most))
}

# The number that a field of a JSON object holds, or $Default where the object leaves the field out.
function Get-Number([object] $Held, [string] $Field, [double] $Default) {
    if ($null -eq $Held -or -not (Test-Field $Held $Field)) { return $Default }
    return [double] $Held.$Field
}

# The name of the domain that a project opens first, from the id of its entry point and the .meta file that holds that
# id. `open <name>` loads it again in place of the world, which clears every history that a renderer keeps.
function Get-EntryDomain([string] $Project) {
    if ($script:EntryDomains.ContainsKey($Project)) { return $script:EntryDomains[$Project] }
    $path = Join-Path (Get-RepositoryRoot) $Project
    $id = (Read-Json $path).entryPoint.id
    $meta = @(Get-ChildItem (Split-Path -Parent $path) -Recurse -Filter '*.domain.meta' |
        Where-Object { (Read-Json $_.FullName).id -eq $id })
    if ($meta.Count -ne 1) { throw "No one domain of $Project has the id $id of its entry point." }
    $script:EntryDomains[$Project] = $meta[0].Name -replace '\.domain\.meta$', ''
    return $script:EntryDomains[$Project]
}

# The domain that holds a view, by the name that `open <name>` takes: the view's 'domain' field of ReferenceViews.json,
# or the domain that the view's project opens first for a view with no such field. This is the one place that reads
# the field, so each tool puts a view in the same domain.
function Get-ViewDomain([object] $ViewJson) {
    if (Test-Field $ViewJson 'domain') { return [string] $ViewJson.domain }
    return Get-EntryDomain $ViewJson.project
}

# The project and the domain of a view as one text. One world holds one domain, so the views of one such text share a
# check of the tags and a build of the scene in Blender.
function Get-ViewWorld([object] $ViewJson) { return "$($ViewJson.project)|$(Get-ViewDomain $ViewJson)" }

# The console lines that put a domain in place of the world of a run that holds the domain its project opens first:
# none for that domain itself, and for another domain the `open` with the wait for it to load.
function Get-OpenCommands([string] $Project, [string] $Domain) {
    if ($Domain -eq (Get-EntryDomain $Project)) { return @() }
    return @("open $Domain", 'wait loaded')
}

# Where each camera of a domain of a project stands and how it is turned, by the name of the entity that marks it:
# every entity that carries the view tag, as the engine itself resolves the world. Magic runs headless one time a
# domain a run, opens the domain when it is not the one the project opens first, and prints them with
# `query domain --tags`, so no script reads a prefab file and no script holds the tag's hash.
function Get-TaggedPoses([string] $Project, [string] $Domain) {
    $key = "$Project|$Domain"
    if ($script:TaggedPoses.ContainsKey($key)) { return $script:TaggedPoses[$key] }
    $out = Join-Path ([IO.Path]::GetTempPath()) "TaggedPoses-$([guid]::NewGuid()).json"
    try {
        & (Join-Path $PSScriptRoot 'Run.ps1') -Headless -Configuration $script:RunConfiguration -Project $Project `
            -Seconds 420 -Commands (@('wait loaded') + @(Get-OpenCommands $Project $Domain) + @(
            "query domain --tags $script:ViewTag --out $out", 'exit')) | Out-Null
        if (-not (Test-Path $out)) {
            throw ("Magic printed no entity tagged '$script:ViewTag' of the domain $Domain of ${Project}: see the " +
                "run's log above.")
        }
        $poses = @{}
        foreach ($entity in (Read-Json $out).entities) {
            if (-not $entity.name) {
                throw "An entity tagged '$script:ViewTag' in the domain $Domain of $Project has no name."
            }
            $transform = $entity.components.Transform
            # A member that holds what a new value of its type holds is not in the JSON: a 0 in a position or a
            # rotation that is there, and a whole rotation that is no turn, which is 0 0 0 1.
            $rotation = if (Test-Field $transform 'rotation') {
                @('x', 'y', 'z', 'w' | ForEach-Object { Get-Number $transform.rotation $_ 0 })
            } else { @(0, 0, 0, 1) }
            $position = if (Test-Field $transform 'position') { $transform.position } else { $null }
            $poses[$entity.name] = @{
                position = @('x', 'y', 'z' | ForEach-Object { Get-Number $position $_ 0 })
                rotation = $rotation
            }
        }
        $script:TaggedPoses[$key] = $poses
        return $poses
    }
    finally {
        Remove-Item $out -ErrorAction SilentlyContinue
    }
}

# The pose that the stored reference of a view and hour was rendered at, which a test sets Magic's camera to, so that
# a test uses the pose of its own reference and needs no run of Magic to ask for one.
function Get-ReferencePose([string] $View, [double] $At) {
    $name = (Get-ReferencePaths $View $At).Name
    $manifest = Read-ReferenceManifest
    if (-not $manifest.ContainsKey($name) -or -not $manifest[$name].pose) {
        throw ("The manifest of the references holds no pose of $name. Render it again with " +
            'tools/Scripts/UpdateReferences.ps1.')
    }
    $pose = $manifest[$name].pose
    return @{ position = @($pose.position); rotation = @($pose.rotation) }
}

# The transform of the entity that one view names: where the camera stands and how it is turned. This is the one place
# that reads a view's camera by a name: the view's 'entity' field of ReferenceViews.json names it, as ReferenceView
# and the view's name in upper camel case, so 'cabin-wall' names 'ReferenceView.CabinWall'. Nothing else matches a
# name: the render script poses its camera from the pose that this function gives. The entity is one of the view's own
# domain (Get-ViewDomain).
function Get-ViewPose([object] $ViewJson) {
    $domain = Get-ViewDomain $ViewJson
    $poses = Get-TaggedPoses $ViewJson.project $domain
    if (-not $poses.ContainsKey($ViewJson.entity)) {
        throw ("No entity '$($ViewJson.entity)' tagged '$script:ViewTag' in a globals.prefab of the domain $domain " +
            "of $($ViewJson.project).")
    }
    return $poses[$ViewJson.entity]
}

# The views of ReferenceViews.json, those of -View alone when it is given. With -CheckTags, in each domain that a view
# names, each view's entity must carry the view tag and each tagged entity must have a view: a camera that no view
# reads, or a view whose camera is not tagged, is a fault of the data that would show as a missing reference much
# later. The check asks Magic for the tagged entities of each such domain, so only UpdateReferences.ps1 makes it; a
# test run reads the poses of its references instead.
function Get-ReferenceViews([string[]] $View, [switch] $CheckTags) {
    # Windows PowerShell gives the whole JSON list as one value, which an assignment unwraps and @() would not.
    $views = Read-Json (Join-Path $PSScriptRoot 'ReferenceViews.json')
    foreach ($world in @(if ($CheckTags) { $views | ForEach-Object { Get-ViewWorld $_ } | Sort-Object -Unique })) {
        $here = @($views | Where-Object { (Get-ViewWorld $_) -eq $world })
        $project = $here[0].project
        $domain = Get-ViewDomain $here[0]
        $poses = Get-TaggedPoses $project $domain
        $named = @($here | ForEach-Object { $_.entity })
        foreach ($entity in $named) {
            if (-not $poses.ContainsKey($entity)) {
                throw ("The view of '$entity' has no entity of that name tagged '$script:ViewTag' in the domain " +
                    "$domain of ${project}: tag it, name the domain that holds it in the view's 'domain' field, or " +
                    'take the view out of ReferenceViews.json.')
            }
        }
        foreach ($entity in $poses.Keys) {
            if ($named -notcontains $entity) {
                throw ("The entity '$entity' of the domain $domain of $project is tagged '$script:ViewTag' and no " +
                    'view of ReferenceViews.json names it in that domain: give it a view with its hours and its ' +
                    'points, or take the tag off.')
            }
        }
    }
    if (-not $View) { return $views }
    $chosen = @($views | Where-Object { $View -contains $_.name })
    if ($chosen.Count -eq 0) { throw "No view of $($View -join ', ') is in ReferenceViews.json." }
    return $chosen
}

# The hours that a run reads of one view: those of -Hour when the run names any, else the view's own.
function Get-ViewHours([object] $ViewJson, [double[]] $Hours) {
    return @(if ($Hours.Count -gt 0) { $Hours } else { $ViewJson.hours })
}

# Starts Blender with a script of tools/Reference and its arguments, and returns the run. Wait-Blender ends each run
# that this function starts. Runs can go at the same time: each is one Blender, on one core.
function Start-Blender([string] $Blender, [string] $Script, [string[]] $Arguments, [int] $Seconds) {
    $path = Join-Path (Join-Path (Split-Path -Parent $PSScriptRoot) 'Reference') $Script
    $out = [IO.Path]::GetTempFileName()
    $failed = [IO.Path]::GetTempFileName()
    # Without --python-exit-code, Blender ends with 0 after a script raises, and only its output says so.
    $quoted = @('-b', '--python-exit-code', '1', '--python', "`"$path`"", '--') +
        @($Arguments | ForEach-Object { "`"$_`"" })
    $process = Start-Process $Blender -ArgumentList $quoted -NoNewWindow -PassThru -RedirectStandardOutput $out `
        -RedirectStandardError $failed
    # Touching the handle keeps the exit code of the process, which Windows otherwise lets go as the process ends.
    $null = $process.Handle
    return [pscustomobject]@{ Process = $process; Out = $out; Failed = $failed; Script = $Script
        Arguments = $Arguments; Seconds = $Seconds; Clock = [System.Diagnostics.Stopwatch]::StartNew() }
}

# Waits for a run of Start-Blender within its time limit, and returns what it printed. A script that raises ends the
# run: the caller never reads a file that the failed script did not write. A run that is still going at the time
# limit, or when the caller fails or is stopped, is ended with each process that it started, such as the Magic that
# BuildScene.py asks for the light.
function Wait-Blender([object] $Run) {
    $process = $Run.Process
    try {
        # The wait is in short parts, so that a stop of the caller reaches the finally at once.
        while (-not $process.WaitForExit(1000)) {
            if ($Run.Clock.Elapsed.TotalSeconds -gt $Run.Seconds) {
                throw "Blender ran past $($Run.Seconds) s: $($Run.Script) $($Run.Arguments)"
            }
        }
        $text = @(Get-Content $Run.Out)
        $errors = @(Get-Content $Run.Failed)
    } finally {
        Stop-Run $process
        Remove-Item $Run.Out, $Run.Failed -ErrorAction SilentlyContinue
    }
    if ($process.ExitCode -ne 0) {
        $text | Write-Host
        throw ("Blender failed with exit code $($process.ExitCode): $($Run.Script) $($Run.Arguments)`n" +
            (@($errors | Select-Object -Last 20) -join "`n"))
    }
    return $text
}

# Runs Blender with a script of tools/Reference and its arguments, within a time limit, and returns what it prints.
function Invoke-Blender([string] $Blender, [string] $Script, [string[]] $Arguments, [int] $Seconds) {
    return Wait-Blender (Start-Blender $Blender $Script $Arguments $Seconds)
}

# What a render of a view and an hour is, apart from the scene: the view's entry, the hour, the samples, the size,
# Cycles' own settings and the version of the picture that the render script states.
function Get-RenderText([object] $ViewJson, [double] $At, [int] $WithSamples, [string[]] $Size) {
    $text = [Text.StringBuilder]::new()
    [void] $text.Append(($ViewJson | ConvertTo-Json -Depth 10 -Compress))
    [void] $text.Append("|$At|$WithSamples|$($Size -join 'x')|")
    # Cycles' own settings reach the render, apart from the samples, which $WithSamples already holds. The limits, the
    # tolerances and the waits of VisualTests.json do not reach it, and its grade is put on the preview pictures after
    # the render, so none of them is hashed: a run that only changes a limit keeps every reference it has.
    $cycles = (Read-Json (Join-Path $PSScriptRoot 'VisualTests.json')).cycles
    foreach ($name in @($cycles.PSObject.Properties.Name | Where-Object { $_ -ne 'samples' } | Sort-Object)) {
        [void] $text.Append("$name=$($cycles.$name | ConvertTo-Json -Depth 5 -Compress)|")
    }
    # The render script counts by the version of the picture that it states, so a change to it that writes only more
    # beside the picture, such as a mask, keeps every reference.
    $script = Get-Content -Raw (Join-Path (Join-Path (Split-Path -Parent $PSScriptRoot) 'Reference') 'BuildScene.py')
    if ($script -notmatch '(?m)^PICTURE_VERSION = (\d+)') { throw 'BuildScene.py states no PICTURE_VERSION.' }
    [void] $text.Append("picture $($Matches[1])|")
    return $text.ToString()
}

function Get-TextHash([string] $Text) {
    $stream = [IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($Text))
    return (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash.Substring(0, 16)
}

# What the Cycles reference of a view was built from as a whole: the render and every file of the project, the render
# script and the add-on. Any change to a file of the scene changes it. The manifest keeps it as `files`, so that a run
# tells a reference whose scene did not change at all with no run of Magic.
function Get-FilesHash([object] $ViewJson, [double] $At, [int] $WithSamples, [string[]] $Size) {
    return Get-TextHash ((Get-RenderText $ViewJson $At $WithSamples $Size) + (Get-ProjectHash $ViewJson.project))
}

# What the Cycles reference of a view was built from, of what can reach its picture alone: the render, the camera, the
# files of the scene that no entity names, each entity that lights or fills the whole scene, and each entity that draws
# within the view's reach, with the files of its model and materials. A change outside the reach, or to a part of an
# entity that the render does not read, keeps the hash. The manifest keeps it as `scene` (Get-PlacedScene).
function Get-SceneHash([object] $ViewJson, [double] $At, [int] $WithSamples, [string[]] $Size) {
    return Get-TextHash ((Get-RenderText $ViewJson $At $WithSamples $Size) + (Get-ReachText $ViewJson))
}

# What of the scene reaches a view, the same at each hour of it, so it is made one time a view a run (Get-SceneHash).
# The scene is the view's own domain (Get-ViewDomain).
function Get-ReachText([object] $ViewJson) {
    $reach = if (Test-Field $ViewJson 'reach') { [double] $ViewJson.reach } else { $script:DefaultReach }
    $domain = Get-ViewDomain $ViewJson
    $key = "$($ViewJson.project)|$domain|$($ViewJson.entity)|$reach"
    if ($script:ReachTexts.ContainsKey($key)) { return $script:ReachTexts[$key] }
    # The text stays in a file beside the digest that it was made from, because a read of the digest of a hundred
    # thousand entities takes many seconds.
    $digest = [IO.Path]::GetFileNameWithoutExtension((Get-PlacedSceneFile $ViewJson.project $domain))
    $held = Join-Path (Get-WorkRoot) "Reach-$(Get-TextHash "$digest|$key").txt"
    if (Test-Path $held) {
        $script:ReachTexts[$key] = [IO.File]::ReadAllText($held)
        return $script:ReachTexts[$key]
    }
    $scene = Get-PlacedScene $ViewJson.project $domain
    $camera = @(foreach ($entity in $scene.Entities) { if ($entity.Name -eq $ViewJson.entity) { $entity } })
    if ($camera.Count -ne 1) {
        throw "No one entity '$($ViewJson.entity)' is in the domain $domain of $($ViewJson.project)."
    }
    $x = $camera[0].X
    $y = $camera[0].Y
    $z = $camera[0].Z
    $text = [Text.StringBuilder]::new()
    [void] $text.Append("camera $($camera[0].Text)`n")
    [void] $text.Append($scene.Files)
    foreach ($entity in $scene.Entities) {
        if ($entity.Kind -eq 'marker') { continue }
        if ($entity.Kind -ne 'global') {
            $dx = $entity.X - $x
            $dy = $entity.Y - $y
            $dz = $entity.Z - $z
            if ([Math]::Sqrt($dx * $dx + $dy * $dy + $dz * $dz) - $entity.Radius -gt $reach) { continue }
        }
        [void] $text.Append("$($entity.Kind) $($entity.Text)`n")
    }
    $script:ReachTexts[$key] = $text.ToString()
    [IO.File]::WriteAllText($held, $script:ReachTexts[$key])
    return $script:ReachTexts[$key]
}
# Every folder whose files the scene is built from: the project's own folder, and the folder of each gem of the
# project's list that is itself a project under samples, such as the shared sample that holds the scripts and the
# assets the cabin uses. A change to one of them moves the picture, so it must mark the references stale.
function Get-ProjectFolders([string] $Project) {
    $root = Get-RepositoryRoot
    $folders = @(Join-Path $root (Split-Path -Parent $Project))
    $samples = @(Get-ChildItem -Directory (Join-Path $root 'samples'))
    foreach ($gem in (Read-Json (Join-Path $root $Project)).gems) {
        $folders += @($samples | Where-Object { Test-Path (Join-Path $_.FullName "$gem.csproj") } |
            ForEach-Object { $_.FullName })
    }
    return @($folders | Sort-Object -Unique)
}

# The files of the look: the folders the scene is built from and the add-on that builds the scene. The render script
# counts by its picture version, in Get-RenderText. Each file counts by what is in it and by its path under the root,
# never by when it was written, so that the hash of a reference is the same in every clone. Only the files that git
# knows count: a file that git ignores, such as a build's output or a scratch file, must not make a reference stale. One
# project is read one time a run, because it is a few seconds of hashing.
function Get-ProjectHash([string] $Project) {
    if ($script:ProjectHashes.ContainsKey($Project)) { return $script:ProjectHashes[$Project] }
    $text = [Text.StringBuilder]::new()
    foreach ($name in Get-ProjectFiles $Project) {
        [void] $text.Append("/$name|$(Get-ContentHash (Join-Path (Get-RepositoryRoot) $name))`n")
    }
    $script:ProjectHashes[$Project] = $text.ToString()
    return $script:ProjectHashes[$Project]
}

# The files of the look under the repository's root, as git names them, in order.
function Get-ProjectFiles([string] $Project) {
    $root = Get-RepositoryRoot
    # The add-on counts by the modules that build the scene, which is every .py of its package but __init__.py: that
    # one holds the operators, the dialogs and the menu items, which no render reads. An edit of it keeps every
    # reference, and an edit of any other module makes them stale.
    $folders = @(Get-ProjectFolders $Project | ForEach-Object { $_.Substring($root.Length + 1).Replace('\', '/') }) +
        @('tools/Blender/*.py', ':(exclude)tools/Blender/*/__init__.py')
    return @(git -C $root ls-files --cached --others --exclude-standard -- $folders | Sort-Object |
        Where-Object { Test-Path (Join-Path $root $_) })
}

# The SHA-256 of a file's bytes, read one time a run.
function Get-ContentHash([string] $File) {
    $full = [IO.Path]::GetFullPath($File)
    if (-not $script:FileHashes.ContainsKey($full)) {
        $script:FileHashes[$full] = (Get-FileHash $full -Algorithm SHA256).Hash
    }
    return $script:FileHashes[$full]
}

# The file that holds the digest of a domain, which one headless run of Magic writes (Get-PlacedScene). The file
# stays for the next runs while the files of the project and the build of Magic are the same, because the run of
# Magic that makes it takes most of a minute. A file of this function or of Get-ReachText that is more than a week
# old goes.
function Get-PlacedSceneFile([string] $Project, [string] $Domain) {
    $key = "$Project|$Domain"
    if ($script:PlacedSceneFiles.ContainsKey($key)) { return $script:PlacedSceneFiles[$key] }
    # The build is the assemblies of Magic and of its gems: the folder also holds the pictures of each run.
    $bin = Join-Path (Join-Path (Join-Path (Get-RepositoryRoot) 'Build') 'bin') $script:RunConfiguration
    $built = (@(Get-ChildItem $bin -File -Filter '*.dll') +
        @(Get-ChildItem (Join-Path $bin 'Gems') -Recurse -File -Filter '*.dll') | Sort-Object LastWriteTimeUtc |
        Select-Object -Last 1).LastWriteTimeUtc.Ticks
    $name = Get-TextHash "$key|$built|$(Get-ProjectHash $Project)"
    $kept = Join-Path (Get-WorkRoot) "PlacedScene-$name.json"
    Get-ChildItem (Get-WorkRoot) -File | Where-Object { $_.Name -match '^(PlacedScene|Reach)-' } |
        Where-Object { $_.LastWriteTimeUtc -lt [DateTime]::UtcNow.AddDays(-7) } | Remove-Item -Force
    if (-not (Test-Path $kept)) {
        $out = Join-Path ([IO.Path]::GetTempPath()) "PlacedScene-$([guid]::NewGuid()).json"
        try {
            & (Join-Path $PSScriptRoot 'Run.ps1') -Headless -Configuration $script:RunConfiguration -Project $Project `
                -Seconds 420 -Commands (@('wait loaded') + @(Get-OpenCommands $Project $Domain) + @(
                "query domain --digest --out $out", 'exit')) | Out-Null
            if (-not (Test-Path $out)) {
                throw "Magic printed no digest of the domain $Domain of ${Project}: see the run's log above."
            }
            Move-Item $out $kept -Force
        }
        finally {
            Remove-Item $out -ErrorAction SilentlyContinue
        }
    }
    $script:PlacedSceneFiles[$key] = $kept
    return $kept
}

# A domain of a project as its files place it, for the hash of each view of it (Get-SceneHash), from one headless run
# of Magic with `query domain --digest`, which opens the domain first when it is not the one the project opens first.
# Magic resolves the prefabs, the transforms and the handles, and prints for each entity its name, its kind, the
# sphere around what it draws, and a digest of what a render of it reads: its components but its tags, and the bytes
# of the asset files that they name, with what those depend on. So no script reads a prefab, and a domain of a hundred
# thousand entities takes seconds. The kinds:
#   drawn   it has a Renderer: it reaches a view when its sphere comes within the view's reach.
#   lamp    it has a PointLight or a RectLight: Cycles' light has no range, so it reaches a view when its place is
#           within the reach.
#   marker  it has only a Transform and tags, as a camera of a view: it is in no picture.
#   global  any other, as the sky or the sun: it reaches each view.
# The files of the scene that no digest read and no prefab holds count for each view, so that what the digest does not
# know of still reaches every view.
function Get-PlacedScene([string] $Project, [string] $Domain) {
    $key = "$Project|$Domain"
    if ($script:PlacedScenes.ContainsKey($key)) { return $script:PlacedScenes[$key] }
    $digest = Read-Json (Get-PlacedSceneFile $Project $Domain)

    $entities = [Collections.Generic.List[object]]::new()
    foreach ($row in @($digest.entities)) {
        $at = @($row.at)
        $entities.Add([pscustomobject]@{
            Name   = $row.name
            Kind   = $row.kind
            X      = [double] $at[0]
            Y      = [double] $at[1]
            Z      = [double] $at[2]
            Radius = [double] $row.radius
            Text   = "$($row.name)|$($row.digest)"
        })
    }

    # The files that no digest read and that no prefab holds: a prefab is in the hash as the entities it places.
    $root = Get-RepositoryRoot
    $read = @{}
    foreach ($file in @($digest.files)) { $read[[IO.Path]::GetFullPath($file)] = $true }
    $text = [Text.StringBuilder]::new()
    foreach ($name in Get-ProjectFiles $Project) {
        if ($name -match '\.prefab(\.meta)?$') { continue }
        $full = [IO.Path]::GetFullPath((Join-Path $root $name))
        if ($read.ContainsKey($full)) { continue }
        [void] $text.Append("/$name|$(Get-ContentHash $full)`n")
    }
    $script:PlacedScenes[$key] = [pscustomobject]@{ Entities = $entities; Files = $text.ToString() }
    return $script:PlacedScenes[$key]
}

# The manifest of the stored references: for each view and hour the hashes of what it was rendered from, `files`
# (Get-FilesHash) and `scene` (Get-SceneHash), and the pose its camera stood at. An entry that holds `hash` alone is
# of a manifest from before `scene`: that hash is its `files`.
function Read-ReferenceManifest {
    $path = Join-Path (Get-ReferenceFolder) 'manifest.json'
    if (-not (Test-Path $path)) { return @{} }
    $manifest = @{}
    foreach ($property in (Read-Json $path).PSObject.Properties) { $manifest[$property.Name] = $property.Value }
    return $manifest
}

function Write-ReferenceManifest([hashtable] $Manifest) {
    $kept = [ordered]@{}
    foreach ($name in @($Manifest.Keys | Sort-Object)) { $kept[$name] = $Manifest[$name] }
    Write-Json (Join-Path (Get-ReferenceFolder) 'manifest.json') $kept 4
}

# Whether the stored reference of a view and hour is there and was rendered from the scene as it is now: 'current',
# 'stale' or 'missing'. A reference whose files did not change is current with no run of Magic. Else it is current
# when what reaches its view did not change (Get-SceneHash).
function Get-ReferenceState([object] $ViewJson, [double] $At, [int] $WithSamples, [string[]] $Size,
        [hashtable] $Manifest) {
    $paths = Get-ReferencePaths $ViewJson.name $At
    if (-not (Test-Path $paths.Picture) -or -not (Test-Path $paths.Mask)) { return 'missing' }
    if (-not $Manifest.ContainsKey($paths.Name)) { return 'stale' }
    $entry = $Manifest[$paths.Name]
    $files = if (Test-Field $entry 'files') { $entry.files } elseif (Test-Field $entry 'hash') { $entry.hash } else { '' }
    if ($files -eq (Get-FilesHash $ViewJson $At $WithSamples $Size)) { return 'current' }
    if ((Test-Field $entry 'scene') -and $entry.scene -eq (Get-SceneHash $ViewJson $At $WithSamples $Size)) {
        return 'current'
    }
    return 'stale'
}

# The state of the stored reference of each view and hour that a run reads, by its name.
function Get-ReferenceStates([object[]] $Views, [double[]] $Hours, [int] $WithSamples, [string[]] $Size) {
    $manifest = Read-ReferenceManifest
    $states = [ordered]@{}
    foreach ($view in $Views) {
        foreach ($at in Get-ViewHours $view $Hours) {
            $states[(Get-ReferencePaths $view.name $at).Name] =
                Get-ReferenceState $view $at $WithSamples $Size $manifest
        }
    }
    return $states
}

# Ends the run before anything slow when a reference is missing, or was rendered from another scene. -AllowStale keeps
# a stale reference, for a person who knows that their change to the scene does not reach the picture.
function Assert-ReferenceStates([object] $States, [switch] $AllowStale) {
    $named = @($States.Keys | Where-Object { $States[$_] -eq 'missing' })
    if ($named.Count -gt 0) {
        throw ("No stored reference of $($named -join ', '). Render it with " +
            'tools/Scripts/UpdateReferences.ps1 and run this again.')
    }
    $named = @($States.Keys | Where-Object { $States[$_] -eq 'stale' })
    if ($named.Count -gt 0 -and -not $AllowStale) {
        throw ("The scene moved on since the reference of $($named -join ', ') was rendered. Render it again with " +
            'tools/Scripts/UpdateReferences.ps1, or compare with the stored one as it is: -Stale.')
    }
}
