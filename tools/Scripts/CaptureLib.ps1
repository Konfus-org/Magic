<#
.SYNOPSIS
The console lines that one run of the visual tests sends to Magic, from the data of the view, its pose and the tier.

.DESCRIPTION
Dot-source it from a script in this folder:

    . (Join-Path $PSScriptRoot 'CaptureLib.ps1')

Get-RunCommands gives back the lines in the order they are sent, the label of each HDR frame that the run takes, and
the moves of the run as the data that tools/Reference/MeasureDenoise.py reads. It starts nothing: a script can print
what a run would send without Magic.
#>

# A rotation turned by so many degrees about the world's up axis, which is how the camera angles of a view are made.
function Get-Turned([double[]] $Rotation, [double] $Degrees) {
    $half = $Degrees * [Math]::PI / 360
    $sine = [Math]::Sin($half)
    $cosine = [Math]::Cos($half)
    return @(
        ($cosine * $Rotation[0] + $sine * $Rotation[2]),
        ($cosine * $Rotation[1] + $sine * $Rotation[3]),
        ($cosine * $Rotation[2] - $sine * $Rotation[0]),
        ($cosine * $Rotation[3] - $sine * $Rotation[1])
    )
}

# The camera's own forward axis, which is where a jump starts from: the third column of the rotation's matrix.
function Get-ForwardAxis([double[]] $Rotation) {
    $x, $y, $z, $w = $Rotation
    return @((2 * ($x * $z + $y * $w)), (2 * ($y * $z - $x * $w)), (1 - 2 * ($x * $x + $y * $y)))
}

# The camera's own right axis, which is where a strafe goes: the first column of the rotation's matrix.
function Get-RightAxis([double[]] $Rotation) {
    $x, $y, $z, $w = $Rotation
    return @((1 - 2 * ($y * $y + $z * $z)), (2 * ($x * $y + $z * $w)), (2 * ($x * $z - $y * $w)))
}

# Where a view is measured: its own pose, and the two angles beside it that the tests measure the same points at. A
# view that is judged by a leak limit alone is measured at its own pose, because no row of it reads another angle.
function Get-Places([hashtable] $Pose, [double] $AngleDegrees, [switch] $AtItsPoseAlone) {
    $places = [Collections.Generic.List[object]]::new()
    $places.Add(@{ label = 'at its own pose'; pose = @($Pose.position + $Pose.rotation) })
    if (-not $AtItsPoseAlone) {
        foreach ($degrees in @(-$AngleDegrees, $AngleDegrees)) {
            $places.Add(@{ label = "turned $degrees degrees"
                side = if ($degrees -lt 0) { 'left' } else { 'right' }
                pose = @($Pose.position + (Get-Turned $Pose.rotation $degrees)) })
        }
    }
    return $places
}

# Whether the rows of a view are the leak at each of its points alone: every point states the light it may hold at
# most, as the sealed room's do. Such a view has no ratio, colour or three-angle row, so the run takes no frame at the
# camera angles beside it.
function Test-LeakView([object] $ViewJson) {
    return @($ViewJson.points | Where-Object { Test-Field $_ 'maxNits' }).Count -eq @($ViewJson.points).Count
}

function Get-PositionCommand([double[]] $Position) {
    return [string]::Format($script:Invariant, 'set player.transform.position ''{{"x":{0},"y":{1},"z":{2}}}''',
        $Position[0], $Position[1], $Position[2])
}

function Get-RotationCommand([double[]] $Rotation) {
    return [string]::Format($script:Invariant,
        'set player.transform.rotation ''{{"x":{0},"y":{1},"z":{2},"w":{3}}}''',
        $Rotation[0], $Rotation[1], $Rotation[2], $Rotation[3])
}

# The command that turns and moves the camera, with the Spin and the Glide script of the shared sample. Both step by
# the frame's own time, so the speeds are of real time whatever the frame rate is. The Glide script moves the camera to
# its right at $MetresPerSecond and forward at $ForwardMetresPerSecond. The player's own controller is kept, because
# the command sets the whole list.
function Get-MoveCommand([object] $Scene, [double] $DegreesPerSecond, [double] $MetresPerSecond,
        [double] $ForwardMetresPerSecond = 0, [double] $Seconds = 0) {
    return [string]::Format($script:Invariant,
        'set player.scriptcontainer ''[{{"id":{0},"degreesPerSec":{1}}},' +
        '{{"id":{2},"metresPerSec":{3},"forwardMetresPerSec":{4},"seconds":{5}}},{{"id":{6},"spin":{{"id":{0}}}}}]''', $Scene.spinScript,
        $DegreesPerSecond, $Scene.glideScript, $MetresPerSecond, $ForwardMetresPerSecond, $Seconds,
        $Scene.controllerScript)
}

# Whether a view is in the domain that holds the moving props of VisualTests.json's scene, the fire and the lantern
# of the cabin. A command that names a prop is an error in a domain that does not hold it, so a view of another domain
# gets none.
function Test-SceneProps([object] $Scene, [object] $ViewJson) {
    return (Get-ViewDomain $ViewJson) -eq $Scene.propsDomain
}

# The commands that hold the ambient floor, and with $HasProps the cabin's own moving props where its Cycles reference
# has them: the fire and the lantern at the strength the prefab gives them, because their Flicker script moves it
# every frame. Every frame that a row reads holds them there, so the two pictures show the same scene.
function Get-HeldSceneCommands([object] $Scene, [double] $Floor, [bool] $HasProps) {
    $commands = @(
        # The ambient floor, white, so the run draws the floor that the leak rows know (tools/Reference/Compare.py): the
        # scene's own floor in nits, or none in a view of leak points alone, whose rows then measure all the light.
        # A fixed floor, as the Cycles reference has no floor that follows the world's light. The line sets each
        # Ambiance of the domain whole, the world's and those of the volumes, which all have the ambiance tag: each
        # gives the same floor, and no ambient light.
        [string]::Format($script:Invariant, 'set ambiance.ambiance ''{{"share":0,"floor":{0},"ceiling":{0}}}''',
            $Floor))
    if (-not $HasProps) { return $commands }
    return $commands + @(
        'set fire.scriptcontainer ''[]''',
        "set fire.pointlight.intensity $(Format-Number $Scene.fireIntensity)",
        'set lantern.scriptcontainer ''[]''',
        "set lantern.pointlight.intensity $(Format-Number $Scene.lanternIntensity)")
}

# The commands that let the same props move again, for the frames taken in motion: the eye reads those frames and no
# row does, so they show the scene as a run of Magic shows it. None for a view whose domain does not hold the props.
function Get-MovingSceneCommands([object] $Scene, [bool] $HasProps) {
    if (-not $HasProps) { return @() }
    return @(
        [string]::Format($script:Invariant, 'set fire.scriptcontainer ''[{{"id":{0},"depth":{1}}}]''',
            $Scene.flickerScript, $Scene.fireFlickerDepth),
        [string]::Format($script:Invariant, 'set lantern.scriptcontainer ''[{{"id":{0},"depth":{1}}}]''',
            $Scene.flickerScript, $Scene.lanternFlickerDepth))
}

<#
.SYNOPSIS
The console lines of one run of Magic, the label of each HDR frame it takes, and the moves it makes.

.DESCRIPTION
It gives back a hashtable of Commands, Labels, Pictures and Moves. Labels holds one label for each HDR frame, in the
order the run takes them, which is how a frame on disk is known again. Pictures does the same for each screen
picture that the commands take, before the one that Screenshot.ps1 takes at the end. Each move of Moves is a label
of a group of frames that MeasureDenoise.py measures together: the frames taken while the move ran, the frames held
still after it, and which edge of the picture the move brought into view.

.PARAMETER Lights
The commands that set the sun and the moon to the hour of the run.

.PARAMETER Metrics
The file that the run writes its GPU metrics to, measured over one second at the view, once the picture has settled.

.PARAMETER ChangedLights
The commands that move them to another hour, which the Full tier measures the settling of. Without them the run makes
no light change.
#>
function Get-RunCommands([object] $ViewJson, [hashtable] $Pose, [object] $Settings, [string] $Tier,
        [string[]] $Lights, [string] $Metrics, [string[]] $ChangedLights) {
    $scene = $Settings.scene
    $frames = $Settings.frames
    $waits = $Settings.waitFrames
    $commands = [Collections.Generic.List[string]]::new()
    $labels = [Collections.Generic.List[string]]::new()
    $pictures = [Collections.Generic.List[string]]::new()
    $moves = [Collections.Generic.List[object]]::new()

    # The wait of one kind: its frames, so that a GPU that other runs share still draws them, then its seconds, so that
    # what settles over time, as the eye's adaptation does, settles the same at any frame rate.
    function Add-Wait([string] $Kind) {
        $commands.Add("wait $($waits.$Kind)")
        if (Test-Field $Settings.waitSeconds $Kind) { $commands.Add("wait $(Format-Number $Settings.waitSeconds.$Kind)s") }
    }

    # Each HDR frame, with the label that names what it holds. A frame takes a frame's time to write, so one frame of
    # waiting follows each.
    function Add-Frames([int] $Count, [string] $Label) {
        for ($i = 0; $i -lt $Count; $i++) {
            $commands.Add('screenshot --hdr')
            $commands.Add('wait 1')
            $labels.Add($Label)
        }
    }

    # One move of the camera: $Start puts it away from the view by what the move covers, $Move is the script that
    # moves it to the view's pose over $Seconds, and $Back sets the pose again when the script stops, because the move
    # runs a frame or two past its time. The frames taken in motion are for the eye; the frames held after it are
    # where the renderer's noise shows.
    function Add-Move([string] $Label, [string] $Start, [string] $Move, [double] $Seconds, [string] $Back,
            [string] $Revealed) {
        $commands.Add($Start)
        $commands.Add("wait $($waits.beforeMove)")
        $commands.Add($Move)
        $commands.Add("wait $(Format-Number $Seconds)s")
        Get-MovingSceneCommands $scene $hasProps | ForEach-Object { $commands.Add($_) }
        Add-Frames $frames.moving "$Label-moving"
        $commands.Add((Get-MoveCommand $scene 0 0))
        $commands.Add($Back)
        $commands.Add('wait 2')
        Get-HeldSceneCommands $scene $floor $hasProps | ForEach-Object { $commands.Add($_) }
        Add-Frames $frames.moveHeld "$Label-held"
        $moves.Add(@{ label = $Label; revealed = $Revealed; moving = "$Label-moving"; held = "$Label-held"
            still = 'still' })
    }

    # The player's own Spin turns the camera from the first frame, so it is stopped and the camera put at the view
    # before any wait. The lights of the hour and the held props follow at once, so that the one settle wait after
    # them settles the picture that the rows read.
    $floor = if (Test-LeakView $ViewJson) { 0 } else { [double] $scene.ambientFloor }
    $hasProps = Test-SceneProps $scene $ViewJson
    $commands.Add((Get-MoveCommand $scene 0 0))
    $commands.Add((Get-PositionCommand $Pose.position))
    $commands.Add((Get-RotationCommand $Pose.rotation))
    $fieldOfView = if (Test-Field $ViewJson 'fieldOfView') { [double] $ViewJson.fieldOfView }
        else { [double] $Settings.fieldOfView }
    $commands.Add("set player.camera.fov $(Format-Number $fieldOfView)")
    $Lights | ForEach-Object { $commands.Add($_) }
    Get-HeldSceneCommands $scene $floor $hasProps | ForEach-Object { $commands.Add($_) }

    # The renderers forget what they keep from the frames before, so that no view carries light over from the view
    # before it, as in a new load. The camera, the lights and the props are set first, so that each history starts at
    # the view. `wait loaded` waits for the flush to end.
    $commands.Add('flush')
    $commands.Add('wait loaded')

    # A view with an opening stops what moves it, opens it while the light floods in, and shuts it before the settle
    # wait, so the rows read the light that is left a few seconds after it shut.
    if (Test-Field $ViewJson 'opening') {
        $opening = $ViewJson.opening
        $commands.Add("set $($opening.tag).scriptcontainer '[]'")
        foreach ($place in @('open', 'closed')) {
            $at = $opening.$place
            $commands.Add([string]::Format($script:Invariant,
                'set {0}.transform.position ''{{"x":{1},"y":{2},"z":{3}}}''', $opening.tag, $at.x, $at.y, $at.z))
            $commands.Add("wait $(if ($place -eq 'open') { $opening.openFrames } else { $opening.closedFrames })")
        }
    }

    Add-Wait 'settle'
    $commands.Add("query metrics gpu --out `"$Metrics`"")

    Add-Frames $frames.still 'still'

    # The two camera angles beside the view, which the three-angle row of each point reads.
    $places = @(Get-Places $Pose $Settings.angleDegrees -AtItsPoseAlone:(Test-LeakView $ViewJson))
    foreach ($place in @($places | Where-Object { $_.ContainsKey('side') })) {
        $commands.Add((Get-RotationCommand @($place.pose[3..6])))
        Add-Wait 'angle'
        Add-Frames $frames.angle $place.side
    }

    # The terms that tools/Reference/Terms.py compares with the reference's Cycles passes one at a time, at the view's
    # pose: the indirect diffuse light as HDR frames, and the albedo and the normals as the screen pictures of their
    # debug views. They come after the angles, so the debug views change nothing that the rows of the picture read,
    # and the camera first goes back to the view. It waits there as long as at an angle, and not as long as at the
    # start: the light and the eye settled at this pose before the angles, and the turn back is as small as they are.
    if ($places.Count -gt 1) {
        $commands.Add((Get-RotationCommand $Pose.rotation))
        Add-Wait 'angle'
    }
    $commands.Add('set DebugViews.Shown DeferredRendering.IndirectDiffuse')
    $commands.Add("wait $($waits.term)")
    Add-Frames $frames.term 'indirect'
    foreach ($term in 'Albedo', 'Normal') {
        $commands.Add("set DebugViews.Shown DeferredRendering.$term")
        $commands.Add("wait $($waits.term)")
        $commands.Add('screenshot')
        $commands.Add('wait 2')
        $pictures.Add($term.ToLowerInvariant())
    }
    $commands.Add('set DebugViews.Shown Final')
    $commands.Add("wait $($waits.term)")

    if ($Tier -eq 'Full') {
        # Every turn goes in the direction that Get-Turned's positive degrees give, so the right edge of the picture
        # is the one that each of them brings into view.
        foreach ($speed in $Settings.turnSpeedsPerSecond) {
            Add-Move "turn$speed" `
                (Get-RotationCommand (Get-Turned $Pose.rotation (-$speed * $Settings.turnSeconds))) `
                (Get-MoveCommand $scene $speed 0) $Settings.turnSeconds `
                (Get-RotationCommand $Pose.rotation) 'right'
        }
        # The strafe of a view that asks for one: the camera starts the distance to its own left and glides to the
        # view's pose, which gives the parallax that a turn alone never shows. It uncovers what nearer things hid all
        # over the picture, so no one edge is the one it reveals.
        if (Test-Field $ViewJson 'strafe') {
            $metres = [double] $ViewJson.strafe.meters
            $over = [double] $ViewJson.strafe.seconds
            $right = Get-RightAxis $Pose.rotation
            $start = @(0, 1, 2 | ForEach-Object { $Pose.position[$_] - $right[$_] * $metres })
            Add-Move 'strafe' (Get-PositionCommand $start) (Get-MoveCommand $scene 0 ($metres / $over)) $over `
                (Get-PositionCommand $Pose.position) $null
        }
        # The jump of a view that asks for one: the camera settles the distance in front of the view, nearer to what
        # it looks at, and then goes back to the view's pose in one frame. The frames from the first one after the jump
        # show whatever the renderer fitted to the near place and has not fitted again yet, such as shadow cascades
        # fitted to a depth range that the GPU gave a few frames late.
        if (Test-Field $ViewJson 'jump') {
            $forward = Get-ForwardAxis $Pose.rotation
            $near = @(0, 1, 2 | ForEach-Object { $Pose.position[$_] + $forward[$_] * [double] $ViewJson.jump.meters })
            $commands.Add((Get-PositionCommand $near))
            Add-Wait 'settle'
            Add-Frames $frames.moving 'jump-moving'
            $commands.Add((Get-PositionCommand $Pose.position))
            Add-Frames $frames.moveHeld 'jump-held'
            $moves.Add(@{ label = 'jump'; revealed = $null; moving = 'jump-moving'; held = 'jump-held'
                still = 'still' })
        }
        # The walk of a view that asks for one: the camera settles the distance behind the view and walks forward to
        # its pose, through a doorway for a view inside a room. Its frames spread over the walk, one every so often, so
        # that the eye sees each step of the way in: a pop, a lag or a leak along it. The frames held after it show
        # what settles late.
        if (Test-Field $ViewJson 'walk') {
            $metres = [double] $ViewJson.walk.meters
            $over = [double] $ViewJson.walk.seconds
            $count = [int] $ViewJson.walk.frames
            $forward = Get-ForwardAxis $Pose.rotation
            $start = @(0, 1, 2 | ForEach-Object { $Pose.position[$_] - $forward[$_] * $metres })
            $commands.Add((Get-PositionCommand $start))
            Add-Wait 'settle'
            Get-MovingSceneCommands $scene $hasProps | ForEach-Object { $commands.Add($_) }
            # The glide stops itself after the walk's seconds, so the frames, which take time to write, never carry the
            # camera past the view's pose.
            $commands.Add((Get-MoveCommand $scene 0 0 ($metres / $over) $over))
            for ($i = 0; $i -lt $count; $i++) {
                Add-Frames 1 'walk-moving'
                $commands.Add("wait $(Format-Number ($over / $count))s")
            }
            $commands.Add((Get-MoveCommand $scene 0 0))
            $commands.Add((Get-PositionCommand $Pose.position))
            $commands.Add('wait 2')
            Get-HeldSceneCommands $scene $floor $hasProps | ForEach-Object { $commands.Add($_) }
            Add-Frames $frames.moveHeld 'walk-held'
            $moves.Add(@{ label = 'walk'; revealed = $null; moving = 'walk-moving'; held = 'walk-held'
                still = 'still' })
        }
        if ($ChangedLights) {
            $ChangedLights | ForEach-Object { $commands.Add($_) }
            Add-Frames $frames.light 'light'
            Add-Wait 'light'
            Add-Frames $frames.still 'lightstill'
            $moves.Add(@{ label = 'light change'; revealed = $null; moving = $null; held = 'light'
                still = 'lightstill' })
        }
    }

    return @{ Commands = @($commands); Labels = @($labels); Pictures = @($pictures); Moves = @($moves)
        Places = $places }
}
