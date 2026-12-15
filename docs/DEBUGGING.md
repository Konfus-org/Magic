# Debugging

## Failures

When an asset or a part of the rendering fails, the frame is still drawn. The failure shows in the picture as a
flashing colour with text, and the log gets one error for it.

### What a failure looks like

The colour tells the kind of thing that failed. The pattern tells how much of it failed:

- **Solid:** the whole thing failed. The colour replaces the surface.
- **Stripes:** one part failed. Diagonal stripes of the colour, each with a black edge, lie over the real surface.

| Kind | Colour | Pattern | Where it shows |
| --- | --- | --- | --- |
| Model | Teal | Solid | A cube in the place of the model |
| Material | Magenta | Solid | The mesh of the entity |
| Shader of a material | Purple | Solid | The mesh of the entity |
| Param of a material | Magenta | Stripes | The mesh of the entity, over its real surface |
| Texture | Amber | Stripes | The mesh of the entity, over its real surface |
| Render pass, resource or shader of a pass | Red | Solid | A line of the banner at the top of the window |

- The text names the kind and what failed, as `Model failed: Models/Bench.fbx`. A line of the banner names what the
  frame lacks, as `AmbientOcclusion lacks a shader`.
- A failed param takes the default of its shader field. A failed texture reads as no texture.
- A sky that failed is not drawn.
- The doc of the renderer tells more about each one, and how a project replaces the shader of the banner
  ([Failures](RENDERING.md#failures)).

### What stays true

- The frame is still drawn. Only the part that failed is missing.
- The log gets one `Log.Error` for each failure, in the first frame it shows in. A failure that goes away and comes
  back logs again.
- A run with `--fail-on-error`, as `Validate.ps1` starts, exits with code `2` at that error.
- A failure that goes away leaves the picture in the next frame.
- A failed material, texture or model loads again when its file changes, and its failure leaves the picture. This is
  also true when no file had its id and a file with that id is added. A material shader that fails stays failed until
  Magic restarts. A file that worked and then fails keeps what loaded before, and the log says so.
- A file that is removed while Magic runs keeps what loaded from it in the picture, and the log says nothing. Its
  failure shows after the next restart.
- A failure reads nothing from disk. Core builds its failure shaders at the start, and the shader of the banner is
  in Core's assembly.

To take a picture of a failure, use `Screenshot.ps1` with `-AllowErrors` and `-Window`
([Screenshot.ps1](TOOLS.md#screenshotps1)).

### Report a failure from a gem

`GpuResources` reports what a step asks it for, so a step does not report these failures again. The step reads
`RenderFrame.LacksResource` after its asks, and returns for this frame when it is true:

- A resource that was not made shows as `<Gem> lacks a resource`.
- A shader that failed to build shows as `<Gem> lacks a shader`, from `GpuResources.IsReady`.
- An upload that the upload ring has no room for shows as `Uploads are dropped`.

A gem that records passes reports a failure of its own in its `Render`, such as a material that it cannot draw:

1. Call `RenderFrame.Fail` with a `RenderFailure` kind, a short constant text for the picture, and the reason for
   the log.
2. Return from the step for this frame. Do not record the passes that need what failed.
3. Try again in the next frame. Call `Fail` again in each frame that still fails.

Do not stop the gem for the rest of the run, and do not log the failure yourself. The graph logs it once.

Core reports two more failures itself, each as a line of the banner:

- A gem whose step takes an input that no listed gem makes.
- A gem that threw in `Render`. Core runs that step again after a pause of a few seconds.

## Vulkan validation

The Khronos validation layer checks each Vulkan call of the VulkanGraphics gem. The log gets one `Log.Error` for each
error that the layer finds. The message ID is in brackets, as `[SYNC-HAZARD-WRITE-AFTER-READ]`.

- The layer is off by default in each build, a Debug build too: it takes about a third of the render thread's frame.
- The setting `Debug.IsValidationOn` turns on the layer in each build. The headless step of `Validate.ps1` sets it,
  so each validation of a change runs with the layer.
- The setting `Debug.IsSyncValidationOn` turns on the layer in each build, and also sync validation. Sync validation
  finds hazards between GPU commands, such as a missing barrier.
- Each of the two settings takes effect at the next start.
- The log line `GPU:` ends with `validating`, or with `validating with sync validation`.
- `query gpu` gives `isValidating` and `isSyncValidating`.

The layer comes with the Vulkan SDK. If the Vulkan loader does not find the layer, the gem does not validate. It logs
a warning, because the setting that asked for the layer then does nothing. `Run.ps1` and `Screenshot.ps1` set `VK_ADD_LAYER_PATH` to the `Bin` folder of the newest SDK
under `C:\VulkanSDK` when no SDK registered its layer and the variable is not set. The messages of the Vulkan loader
itself, of the `General` type alone, log at Info: they say nothing about what Magic does.

To run a sample with sync validation:

```powershell
tools/Scripts/Run.ps1 -Headless -Configure 'Debug.IsSyncValidationOn=true' -Commands 'wait loaded', 'exit'
```

The visual tests validate in the same run with `-Validate`
([Reference views](#reference-views)).

A headless run ends at the first error, so it shows only the first error that the layer finds.

## RenderDoc capture

The console command `render-doc` of the RenderDoc gem writes the next frames to a RenderDoc capture file, which you
open in RenderDoc. It captures only when RenderDoc started Magic, on Windows. Magic never loads RenderDoc itself.

1. Install [RenderDoc](https://renderdoc.org).
2. List `RenderDoc` in the gems of the project, as the MountainCabin sample does. Build Magic.
3. Start Magic from RenderDoc. In the RenderDoc window, use **Launch Application**. Or, on the command line:

   ```powershell
   renderdoccmd capture Build/bin/Debug/Magic.exe open samples/MountainCabin/MountainCabin.magic
   ```

4. When the frame that you want to see shows, type `render-doc` into the terminal of Magic. To capture more than one
   frame, type `render-doc --frames <n>`.
5. Find the path of the capture file in the log, in the line `RenderDoc wrote the capture`. The file is in
   `Captures/` beside Magic.
6. Open the file in RenderDoc.

A capture holds whole frames that the window presents. A headless run presents none, so `render-doc` logs an error
there and captures nothing. When RenderDoc did not start Magic, the log gets `RenderDoc is not attached`, and the
command does nothing else.

An agent captures and reads a capture with two scripts, and needs no install but RenderDoc:

```powershell
tools/Scripts/Capture.ps1 -View cabin-wall -Hour 12                 # prints the path of the .rdc
tools/Scripts/ReadCapture.ps1 -Capture <file.rdc> -Ask actions       # each event id, its name and its targets
tools/Scripts/ReadCapture.ps1 -Capture <file.rdc> -Ask textures      # each texture by Magic's name
tools/Scripts/ReadCapture.ps1 -Capture <file.rdc> -Ask pixel -X 800 -Y 450 -Texture Final
tools/Scripts/ReadCapture.ps1 -Capture <file.rdc> -Ask event -Event <id>
```

`Capture.ps1` starts Magic through `renderdoccmd`, puts the camera at the view with `view`, holds the hour and
captures one settled frame. `ReadCapture.ps1` runs `tools/Reference/RenderDoc.py` inside RenderDoc's own
`qrenderdoc.exe`, which holds RenderDoc's Python module. Its window shows for the few seconds that the script runs.

What it can and cannot tell:

- The pixel history lists the draws, clears and copies that wrote a pixel, with the value before and after, and the
  test that rejected a draw (depth, back face, scissor). The history of RenderDoc on Vulkan does not list a write
  from a compute shader. Use it on the textures that draws write: the G-buffer (`Normal`, `Motion`, `Albedo`,
  `Metallic`, `Emission`), `Depth`, `Final` and the swapchain.
- `-Texture` takes the name of a texture, or a part of a name. A whole name comes before a part, and case does not
  count: `Depth` reads `Depth`, not `Depth pyramid`. If more than one name holds the part, the script stops and
  lists those names. `textures` lists all the names.
- A texture that lives only in a frame, as each of these targets, is in the capture one time for each frame in
  flight, each time under the same name. The script reads the one that the most events of the captured frame
  write. Its first line then says which one it read, and how many events write each of the others.
- For a depth texture, the history shows the depth and not a colour.
- `event` lists the targets of an event and the descriptors that its shaders use statically. A shader that reads
  the bindless heap reads more than RenderDoc lists.

The recipes, each from the [rendering skill](skills/rendering/SKILL.md)'s Verification loop:

| Fault | Read |
| --- | --- |
| An object that does not show | `pixel` on a target of the prepass, as `Metallic`, at the object: no draw is a culling or a missing instance. A rejected draw names the test that failed |
| A wrong colour or light | `textures`, then `Probe.py` on the HDR frame of the run, and the pass that writes the term: `actions` gives its event, `event` its targets |
| A shadow that does not fit | `actions` for the passes of the sun's shadow, then `event` on each, to see what it writes |
| One pixel that is wrong | `pixel` on `Final` and on the depth, then the passes after the event that last wrote it |

## ImGuiDebugUI

Draws the debug UI with [Dear ImGui](https://github.com/ocornut/imgui). Provides `IDebugUI`.

The debug UI shows text over the game. A gem or script can show a few words at a place in the world, and lines at
the left of the picture: what gems and scripts show each frame, then the lines logged with `onScreen`, each for some
time. Other gems draw their debug windows with its widgets: labels, buttons, fields, headers,
tables and tooltips. A window does not go in another window, so end a window before the next one begins.

In the `.magic` file of a project, list it with the GPU provider and the shader compiler. Magic makes a gem
that takes `IDebugUI` after this gem.

- The UI draws over the window image, so it shows over the world. It is not in screenshots. A headless run has no
  window, so it draws no UI.
- Lines that gems show always show.
- Text in the world shows only within 50 metres of the camera. Its tooltip shows while the mouse is on it.
- `IDebugUI.IsEnabled = false` hides all of the UI: its windows, its text and the lines of the log. The UI then takes
  no clicks or keys, and the key of the error report does nothing. Set it to `true` to show the UI again.
- Lines logged with `onScreen` show at all times, for 5 seconds or the `showForSec` of the log call.
- The setting of the gem, `Debug.UiScale`, is in `ImGuiDebugUISettings`. `query Debug` lists it.
- Without a gem that provides `IInput`, you cannot click or type in the UI. Without a gem that provides `IClipboard`,
  you cannot copy or paste.
- The UI draws nothing while its shaders build. When a shader of the UI or one of its buffers failed, the banner shows
  `ImGuiDebugUI lacks a shader` or `ImGuiDebugUI lacks a resource`, and the UI tries again in the next frame
  ([Report a failure from a gem](#report-a-failure-from-a-gem)).

## DebugTools

Draws debug lines and windows for the measurements of the meters and for the settings of the gems. It provides
nothing. It needs a gem that provides `IDebugUI`.

| Tool | Shows |
| --- | --- |
| Counter | The frame rate, the frame time, and the memory of the GPU and the process, in the top-left corner |
| Stats | Each instrument of the `Magic.*` meters and the `System.Runtime` meter of .NET |
| Settings | The settings of each gem |

- In a Debug build, the counter shows from the start. In other builds, its key shows it.
- The counter line is the first line of the debug text. While a load of the world runs, two lines come under it: what
  it loads, and, indented, what it does now. `World.Loading` gives them.
- The gem collects the numbers every half second, and only while the counter or the stats window shows.
- The settings of the gem, with the key of each tool, are in `DebugToolsSettings`, in the `Debug` category.
  `query Debug` lists them.
- Without a gem that provides input, no key works.

### Stats

The stats window has sections that fold:

- **CPU** shows the frame of the game thread and of the render thread. Under each, it shows the time of each step of
  Core and of the hooks of each gem, the slowest first.
- **GPU** shows what the GPU provider tells about the API and the GPU, its frame and its passes.
- **Memory** shows the memory of the process and the GPU, then the instruments of Core, the process and each gem.
- **Other** holds the other instruments, by meter.

A histogram shows its mean, its count each second and its maximum. A counter shows its increase and its increase each
second. A gauge shows its last value.

### Settings

- A change applies at once.
- A setting marked `(restarts)` applies when you click its button. This restarts the run.
- **Save** keeps the settings for this user and project.

## Reference views

A reference view is a fixed camera in a sample project, with hours and named points, where Magic's light is measured
against a render of the same scene in Blender Cycles. The hours and the points are in
`tools/Scripts/ReferenceViews.json`, under the view's name. The Cabin domain of the MountainCabin sample holds each
view that names no domain. A view of another domain names it in its `domain` field
([Tools](TOOLS.md#visualtestsps1)). The faults that these pictures must reject are in the
[rendering skill](skills/rendering/SKILL.md).

The Blender add-on in `tools/Blender/magic_domain` builds the scene from the files that Magic loads: the domain's
prefabs at their chunk corners, their models, the materials and their textures, the planar texture coordinates that
Magic gives a mesh without them, the lights with their range, the glass, and the sky with the sun or the moon of an
hour. It also puts an empty at each entity that only stands somewhere, which holds that entity's name and its tags.
The two scenes are the same scene, so a difference between the two pictures is a fault in one of them. What the
add-on cannot copy is listed at the top of `tools/Blender/magic_domain/__init__.py`.

`tools/Reference/BuildScene.py` renders the views: it asks the add-on for the scene, poses the camera at the view,
sets the hour, sets Cycles and writes a linear HDR EXR of each job, with the mask that keeps the sky out of the
numbers. It needs no install of the add-on: it puts `tools/Blender` on Python's path and imports the package from
there. `--magic` gives it the Magic program that answers the light of each hour and the component types, and it
builds none.

`tools/Scripts/UpdateReferences.ps1` is the one script that runs Cycles. It renders the reference of each view and
hour and stores it in the repository ([Tools](TOOLS.md#updatereferencesps1)):

| Where | What |
| --- | --- |
| `tools/Reference/References/<view>-<hour>.exr` | The light of the reference, half floats, with its mask beside it |
| `tools/Reference/References/<view>-<hour>-passes.exr` | With `-Passes`: Cycles' light, colour and normal passes of the same render, which the term rows compare with |
| `tools/Reference/References/<view>-glass.png` | Where the camera sees glass first, white, which the term rows leave out. Of the view alone, as the mask is |
| `tools/Reference/References/manifest.json` | The hash of what each reference was rendered from, and the pose it was rendered at |
| `tools/Reference/Previews/<view>-<hour>-cycles.jpg` | The reference as a photograph, which the docs show |

Run it by hand after a change to the scene: the materials, the models, the lights, a view's camera, the hours, or
the modules of the add-on that build the scene. A reference's hash holds the files of the project, those modules and
the `PICTURE_VERSION` that `BuildScene.py` states, so a change to one of them marks the references stale. Raise
`PICTURE_VERSION` with each change to `BuildScene.py` that can change a rendered picture. A change that only writes
more beside the picture, such as a mask, keeps it: `UpdateReferences.ps1 -Masks` then writes the masks of the views
in seconds, with no render. The add-on's menu code is not in the hash, because it does not reach a render.

To look at a domain in Blender yourself, or to lay one out there, install the add-on. It gives Blender
File > Import > Magic (.magic), which the reference renders use, and File > Export > Magic (.magic), which writes a
domain back. How to build its zip and install it, what the import makes and what the export writes and skips, are in
[its README](../tools/Blender/README.md).

Each view's camera is posed by an entity of the `globals.prefab` of the view's domain, with only a `Transform` and the
tag `render-reference`, named `ReferenceView.<Name>`. Magic finds that entity by its tag, and the Blender scene gets
the pose that Magic found, so the two cameras stand in the same place. In each domain that a view names, a tagged
entity that no view names, and a view whose entity is not tagged, both end a run with a message that names it.

A tool reads the scene from the engine, not from the asset files. The commands that print what the engine knows, and
how to get their JSON from a headless run, are in
[the rendering values](skills/rendering/VALUES.md#the-engines-own-commands).

These parts of the tools still hold a copy of a rule of the engine's, which the engine can move away from. Read the
engine's own code before you trust one of them, and replace the copy with a command where you can:

| The copy | In |
| --- | --- |
| The prefabs of a domain, their records and the places they put an entity | `tools/Blender/magic_domain/domain.py` and `project.py` |
| A material's maps and values, and the planar texture coordinates of a mesh without them | `tools/Blender/magic_domain/materials.py` and `meshes.py` |
| A lamp's reach from its intensity | `tools/Blender/magic_domain/lights.py` |
| The transmittance of the air | `tools/Blender/magic_domain/lights.py` |

To run every visual test:

1. Install Blender 5.3 or later. The tools look for it at the Steam path in the script. Give another path with
   `-Blender`. Then install the packages that the reference tools need into Blender's own Python:
   `"<Blender>/python/bin/python.exe" -m pip install -r tools/Reference/requirements.txt`.
2. Run `tools/Scripts/VisualTests.ps1`. Give `-View` and `-Hour` a list to run part of the set. Give `-Tier Quick`
   to leave out the turns, the strafe and the light change, which is about half the time of a run. It prints PASS
   or FAIL for each measurement against the limits in `tools/Scripts/VisualTests.json`.
3. Read the paths it prints. Open the report page, then look at each picture at full size.

Magic loads one time for each project and hour, and each load waits for a free run slot. It takes every view of that
hour in the load, and the comparison measures them as soon as the load ends. Before each view it opens the view's
domain again, which clears the light that the renderer keeps in world space, so no job carries light over from the
one before. Its window is pinned to the size of `picture` in `tools/Scripts/VisualTests.json`, which is the size the
references are rendered at, so that a run on any display measures the same picture. Give `-Validate` to run it with
Vulkan validation and sync validation on: the log row then counts each validation error, and a run that did not
validate stops.

The tests render nothing. They read the stored reference of each view and hour, and a reference that is not there, or
that was rendered from a scene that has moved on, ends the run before Magic starts and names what to render again. To
compare with a stored reference that the scene has moved on from, give `-Stale`: the table of that view then says
STALE. Cycles' own settings are data: `BuildScene.py` takes them by name with `--settings`, or in a `settings` key of
a job.

To look at one view alone, run `tools/Scripts/VisualTests.ps1 -View cabin-wall -Hour 12 -Tier Quick`.
Without `-View` it runs every view, and without `-Hour` each of the view's hours.

Each run keeps its own folder, `Screenshots/Reference/<date>-<time>-<commit>` beside Magic, with `-changed` after the
commit when the checkout held edits. In it, `<view>-<hour>` holds Magic's still frames (the others are deleted once
measured, because the frames of a Full run of every view and hour are about 115 GB), the ratio map, the FLIP map, the
side-by-side picture, the crops and the measurements of that view and hour. The report page of the whole run, `report.html`,
and its rows, `rows.json`, are written beside those folders. Open it first: it holds each view and hour's table and
its pictures, the failing rows first. Every picture but the ratio map and the FLIP map gets the exposure and the
grade.

How to read the rows:

- The rows judge contrast, not absolute brightness. Magic does not have to match the light of Cycles in nits. It must
  match the relations in the light: the darks against the brights, a room against its window, a shadow against the
  lit ground, a corner against the open wall.
- Before it measures, the comparison divides Magic's light by the median patch ratio of the view and hour. This
  median is Magic's exposure against Cycles. All the rows, the maps and the crops after it read this relative light.
- `patch ratio median` and `indirect ratio median` are the two medians before the division. They are information
  only: they have no limit and never fail.
- `patch ratio 10th, relative` and `patch ratio 90th, relative` are the percentiles of the patch ratios over their
  median. They show the parts of the picture that are darker or brighter than the rest, against Cycles.
- `contrast` is the spread of Magic's patch light (the 90th percentile over the 10th) over the same spread of Cycles'.
  1 is the same contrast. Under 1, Magic is flatter. Over 1, Magic is harsher.
- The `indirect` rows do the same for the indirect diffuse term, over its own median.
- The `leak at <point>` rows stay absolute, in nits. A leak is light where there must be none, at any exposure. A row
  is the light above the ambient floor (`Rendering.AmbientFloor`): every surface gets that small light in nits, which
  no occlusion takes away, so no picture is pitch black. A view of leak points alone, as the sealed room, runs with no
  floor, so its rows measure all the light. In another view the run sets the floor white to the scene's `ambientFloor`
  in `VisualTests.json`, in nits, and the row takes the whole floor away. Each run turns off the floor that follows
  the world's light (`Rendering.IsAmbientFloorLit`), which the Cycles reference does not have.
- A fault that you see fails, also when every row passes. A picture that is closer to the brightness of Cycles is
  never a reason to accept a fault.

How to read the side-by-side picture, `side.png`:

- All of Magic's picture is on the left and all of the reference's on the right, each whole. Look at every part of
  both: a fault can be anywhere in the view, not only at its points.
- Magic's picture is the relative light: its median patch ratio is 1. Then both pictures get one exposure, taken from
  the reference's median, then the scene's look: the grade of `tools/Scripts/VisualTests.json`, then one AgX curve.
  The two pictures get the same numbers, so you compare their contrast, not their brightness.
- The measurements and the ratio map stay the light before the exposure and the grade.
- The preview of the same view and hour is `tools/Reference/Previews/<view>-<hour>-cycles.jpg`.

How to read the ratio map:

- It compares the relative light before the exposure, so the exposure does not change it.
- Grey is the median ratio. Red is brighter than the reference against the rest of the picture, blue is darker. Full
  red is 8 times or more, and full blue an eighth or less.
- A thin line along an edge is the jitter of Magic's picture, not a fault.

How to read the FLIP map:

- It is NVIDIA's FLIP: the difference that a person sees between the two pictures, at the comparison's exposure.
- Black is no difference. The brighter a pixel is, the more a person sees there.
- The `mean FLIP` row is the mean of this map.

The table gives each point's name, its place as a part of the picture's width and height, Magic's relative light over
the reference's, and the colour of each as red over green and blue over green.

The crops, each listed with its caption under `pictures` in `metrics.json`:

- `suspects/`: the 10 patches where Magic's light and the reference's differ most, in both directions. Each is a crop
  of Magic beside the reference at the crop's own exposure, with its ratio map, so a dark leak shows.
- `terms/albedo/` and `terms/indirect/`: the same for Magic's albedo against Cycles' Diffuse Color, and for Magic's
  `IndirectDiffuse` view against Cycles' Diffuse Indirect. Both are the light that a white diffuse surface reflects.
  Pixels seen through glass are left out, by the view's mask of the glass, and the albedo is compared only where
  Cycles' Diffuse Color holds a colour: it is black on a metal and on a part that only glows. `normal-angle.png` is
  the angle between the two pictures' normals.
- `flicker/`: the patches that move most over the still frames, and `grain/`: the patches with the most fine detail
  of light over albedo that the reference does not have, on flat surfaces. Both at twice the size.

The term rows need the reference's passes (`UpdateReferences.ps1 -Passes`). Cycles counts the light of the sky as
direct light, and Magic traces it with the indirect light, so where a surface sees the sky Magic's indirect term holds
more than the reference's. The rows do not take that out.

How to read the verdict beside PASS or FAIL:

- `-Against <the folder of a run>` compares each row with that control run: a run of the merge target's code on this
  machine. A run without it prints no verdict.
- WORSE means that the row moved away from its limit by more than the larger of its tolerance and the control's
  spread, BETTER that it moved towards it by that much, and SAME that it moved less. A control from `-Repeat 3` has a
  spread for each row. The tolerances are in `tools/Scripts/VisualTests.json`.
- The command ends with 0 when every row passes, 2 when rows fail but none is WORSE, and 1 when a row is WORSE or
  the run broke.
- `-Repeat <n>` runs each view and hour n times and prints the spread of each row. It judges no control.

A row whose limit key is not in the limits file prints "no limit yet" and fails nothing. A row with no limit key
prints "information" and fails nothing. A row whose limit the file
marks as a proposal prints "proposed": the tools set that limit, and only the user makes it final. The reason of each
limit that the tools set from data is under `limitReasons` in the limits file.

`tools/Reference/Probe.py` prints the light of an EXR or a PFM at a pixel, over a region or at a named point of a
view, in nits, with no Blender scene. Run it with Blender's own `python.exe`. `--pass` reads one pass of a passes file.

The tool holds the day at the hour with `set Day.Hour`, so each `DayCycle` keeps the sun at the hour and the moon
opposite it.

These cannot be the same in the two pictures, so a difference there can come from the tool:

- The flicker of the fire and the lantern. Cycles uses their set intensity.
- The effects of a `PostProcessing`, everywhere or in a volume, such as an ambient light or a volume that keeps the
  light of the sky out. The tool builds none of them, so the fill light in such a volume differs.
- The disc of the sun and of the moon, which Magic draws and the tool does not. The sun lamp has the angle across
  that softens Magic's shadow of the sun (`SHADOW_DISC_DEGREES`).
- The light of the sun through the air. The tool dims the sun lamp by the transmittance of the air
  (`air_transmittance`), and Magic does not.
- The shadow of a pane of glass. The pane of the tool dims the light behind it. A material of Magic that is not
  opaque or masked casts no shadow, unless its `CastsShadows` says that it does.
- The stars, which Magic does not draw.

A renderer, a point light or a rect light with `IsShadowless` casts no shadow in the tool, as in Magic.

The window glass is not one of these. The reference's grey frosted pane is what Magic's own `Glass` material asks
for, and Magic's clear pane is the one that differs.

To add a view:

1. Add an entity named `ReferenceView.<Name>` with only a `Transform` and the tag `render-reference` to the
   domain's `globals.prefab`. A positive pitch turns the camera down.
2. Add the view to `ReferenceViews.json`: its name, its project, that entity's name, its hours and its named
   points. The vertical field of view is always 60 degrees.
3. If the domain is not the one that the project opens first, add its name to the view as `"domain": "<name>"`.
4. Render its references: `tools/Scripts/UpdateReferences.ps1 -View <name>`.

A view's data can also hold:

| Key | What it does |
| --- | --- |
| `"domain": "<name>"` | The view is in the domain of that name, as `open <name>` takes it, and not in the domain that the project opens first. Each tool opens that domain for the view |
| `"strafe": {"meters": <m>, "seconds": <s>}` | The camera glides that far along its own right axis in that time, which uncovers what nearer things hid |
| `"walk": {"meters": <m>, "seconds": <s>, "frames": <n>}` | The camera settles that far behind the view and walks forward to its pose in that time, with the Glide script's forward speed. It takes n frames spread over the walk, for the eye, and then the held frames of a move. A view inside a room walks in through its door |
| `"jump": {"meters": <m>}` | The camera settles that far in front of the view, then goes back in one frame: the jump's settle row shows what lags a sudden move |
| `"opening": {"tag": <tag>, "open": <position>, "closed": <position>, "openFrames": <n>, "closedFrames": <n>}` | Before the settle wait, the run stops the scripts of the entity with that tag, moves it to its open position, waits `openFrames` while the light floods in, moves it back to its closed position and waits `closedFrames`. The rows then read the light that is left that long after it shut. The positions are in the world, as a child of a prefab stands once it loads. The sealed room's roof is one |
| `"maxNits": <number>` on a point | Marks the point a leak point: it gets a `leak at <point>` row, which is the light that Magic leaves there, judged by the `leakNits` limit. The number of the field is the mark alone. A view whose every point states one, such as the sealed room, is measured at its own pose alone. Such a view, when it has a point, also gets the row `leak at the brightest pixel`: the brightest pixel of the whole picture, which finds a leak of a few pixels between the points |

To add a point, add its name and its world position to the view. The tool projects it through the view's camera on
each run, so the point stays on the same surface at any resolution. Keep a point off the glass and off the doorway. A
point that falls outside the picture at any of the three camera angles is an error, not a measurement.
To find the world position of a pixel, take a screenshot with the `Output.Depth` debug view. Then run
`tools/Reference/Compare.py` with the view, its pose, `--pick <x> <y>` and `--depth <screenshot>`. The view is linear
from white at the camera to black at `View.DepthViewFar`, and a picture holds 256 steps of it. Thus a smaller
`View.DepthViewFar` gives a more accurate position. If the run does not use the default of 100, give the value with
`--far`.

## Measuring

Core and each gem publish their measurements on their own `System.Diagnostics.Metrics` meter.

- Core uses the `Magic.Core` meter. A gem uses `Magic.Gems.<Gem>`, with instruments named
  `magic.gems.<gem_snake_case>.*`.
- Time is in seconds. Memory is in bytes.
- Magic makes the meter of a gem with the gem, and disposes it with the gem.

To publish a measurement from a gem:

1. For a value of each frame, record a gauge each frame. Do not make an observable gauge.
2. To time work, use a histogram of seconds with its `Start` and `RecordSince`. They do nothing while nothing listens.
3. For a number that the OS keeps for the whole process, use an observable gauge. Magic reads it when it needs it.

Where a measurement shows in the stats window:

- Core times the hooks of each gem and its own steps. A gem needs nothing more to show under CPU.
- An instrument named `gpu.*` shows under GPU. The values of its tags are the rows of a fold of its own. The tags of
  the meter are above it.
- An instrument in bytes shows under its gem in Memory. An instrument named `memory.usage` is the total of the gem.
  `gpu.memory.usage` also shows in the counter as the memory of the GPU. It is the VRAM alone. The host memory and
  the driver's numbers have other names, so the counter does not count them.
- `process.memory.usage` is the RAM in the counter and in the Memory header. The platform gem publishes it. Without a
  platform gem, they show the working set of .NET, which also counts the pages that the process shares.
- A line under the Memory header splits the RAM into two parts. The .NET GC heap is the memory that the GC committed
  at its last collection. The native and driver part is the rest of the RAM. Native libraries and the GPU driver hold
  it. The line shows after the first collection.

The console command `query stats [category] --every <seconds>` of Core logs the instruments as text, each so many seconds. It works
with or without the debug tools gem. The line of a histogram gives its mean, its count each second, its 99th percentile and its maximum. For example, `query stats gpu --every 30` logs the instruments with `gpu` in their name.
`query stats load` prints the load instruments, such as the time of each phase of an asset load and of a world load, summed since
the process started.
