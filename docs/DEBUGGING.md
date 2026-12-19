# Debugging

## Failures

When an asset or a part of the rendering fails, the frame is still drawn, and only the part that failed is missing.
The failure shows in the picture as a flashing colour with text, and the log gets one error for it.

### What a failure looks like

The colour tells the kind of thing that failed. The pattern tells how much of it failed:

- **Solid:** the whole thing failed. The colour replaces the surface.
- **Stripes:** one part failed. Diagonal stripes of the colour, each with a black edge, lie over the real surface.

| Kind | Colour | Pattern | Where it shows |
| --- | --- | --- | --- |
| Model | Teal | Solid | A cube of one metre in the place of the model |
| Material | Magenta | Solid | The mesh of the entity |
| Shader of a material | Purple | Solid | The mesh of the entity |
| Param of a material | Magenta | Stripes | The mesh of the entity, over its real surface |
| Texture | Amber | Stripes | The mesh of the entity, over its real surface |
| Render pass, resource or shader of a pass | Red | Solid | A line of the banner at the top of the window |

- The text names the kind and what failed, as `Model failed: Models/Bench.fbx`. A line of the banner names what the
  frame lacks, as `AmbientOcclusion lacks a shader`.
- A failed param takes the default of its shader field. A failed texture reads as no texture.
- A sky that failed is not drawn.
- How many lines the banner has, and how a project replaces its shader, are in [Failures](RENDERING.md#failures).

### What stays true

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

The render graph reports what a step asks it for, so a step does not report these failures again. The step reads
`RenderFrame.LacksResource` after its asks, and returns for this frame when it is true:

- A resource that was not made shows as `<Gem> lacks a resource`.
- A shader that failed to build shows as `<Gem> lacks a shader`, from `RenderGraph.IsReady`.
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

- The layer is off by default in each build, a Debug build too, because it costs frame time.
- The setting `Debug.IsValidationOn` turns on the layer in each build. The headless step of `Validate.ps1` sets it,
  so each validation of a change runs with the layer.
- The setting `Debug.IsSyncValidationOn` turns on the layer in each build, and also sync validation. Sync validation
  finds hazards between GPU commands, such as a missing barrier.
- Each of the two settings takes effect at the next start.
- The log line `GPU:` ends with `validating`, or with `validating with sync validation`.
- `query gpu` gives `isValidating` and `isSyncValidating`.

The layer comes with the Vulkan SDK. If the Vulkan loader does not find the layer, the gem does not validate. It logs
a warning, because the setting that asked for the layer then does nothing. `Run.ps1` and `Screenshot.ps1` set
`VK_ADD_LAYER_PATH` to the `Bin` folder of the newest SDK under `C:\VulkanSDK` when no SDK registered its layer and
the variable is not set. The messages of the Vulkan loader itself, of the `General` type alone, log at Info: they
say nothing about what Magic does.

To run a sample with sync validation:

```powershell
tools/Scripts/Run.ps1 -Headless -Configure 'Debug.IsSyncValidationOn=true' -Commands 'wait loaded', 'exit'
```

A headless run ends at the first error, so it shows only the first error that the layer finds.

To validate the reference views, run the visual tests with `-Validate`, in a run of its own
([Run the visual tests](#run-the-visual-tests)). The run then has Vulkan validation and sync validation on. It stops
at the first validation error, and it stops when Magic did not validate. Do not measure in that run.

## RenderDoc capture

The console command `render-doc` of the RenderDoc gem writes the next frames to a RenderDoc capture file, which you
open in RenderDoc. It captures only when RenderDoc started Magic, on Windows. Magic never loads RenderDoc itself.

1. Install [RenderDoc](https://renderdoc.org).
2. List `RenderDoc` in the gems of the project, as the samples do. Build Magic.
3. Start Magic from RenderDoc. In the RenderDoc window, use **Launch Application**. Or, on the command line:

   ```powershell
   renderdoccmd capture Build/bin/Debug/Magic.exe open samples/Samples.magic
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

`ReadCapture.ps1` shows the window of RenderDoc's `qrenderdoc.exe` for the few seconds that it runs.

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

### When RenderDoc crashes

RenderDoc 1.47 can crash when its window starts, before it opens a capture. This occurs when two conditions are true:

- The setting "Enable python debugging" of RenderDoc is on. It is on by default.
- RenderDoc finds a debugpy, for example the one of VS Code's Python Debugger extension.

RenderDoc then loads debugpy before it loads its own Python stubs. If the load is slow, a fault in RenderDoc uses a
stub that is not loaded yet, and qrenderdoc crashes. The load is slower when other programs use the CPU, for example
a build or a run of Magic. The capture and Magic are not the cause.

To stop the crash:

1. In RenderDoc, open **Tools > Settings > Python**.
2. Clear **Enable python debugging (restart required)**.
3. Close RenderDoc.

`ReadCapture.ps1` writes a warning when the setting is on and RenderDoc can find a debugpy. When qrenderdoc crashes,
the script closes RenderDoc's crash report and tries again, up to 3 times.

Each crash of qrenderdoc leaves a report in `%TEMP%\RenderDoc\dumps`: a `.zip` with the log and the minidump. The
logs in `%TEMP%\RenderDoc` do not show each run, because RenderDoc deletes the log of some runs that end well.

## ImGuiDebugUI

Draws the debug UI with [Dear ImGui](https://github.com/ocornut/imgui). Provides `IDebugUI`.

The debug UI shows text over the game. A gem or script can show a few words at a place in the world, and lines at
the right of the picture: what gems and scripts show each frame, then the lines logged with `onScreen`, each for some
time. Other gems draw their debug windows with its widgets. A window does not go in another window, so end a window
before the next one begins. A window opens at the `WindowPosition` that `BeginWindow` gives it, the top-right corner
when it gives none. New windows at the same corner go side by side, toward the middle.

In the `.magic` file of a project, list it with the GPU provider and the shader compiler. Magic makes a gem
that takes `IDebugUI` after this gem.

- The UI draws over the window image, so it shows over the world. It is not in screenshots. A headless run has no
  window, so it draws no UI.
- Lines that gems show always show.
- Text in the world shows in each camera's part of the window, only within 50 metres of that camera. Its tooltip shows
  while the mouse is on it. The text does not show in a render texture.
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
| Counter | The frame rate, the frame time, and the memory of the GPU and the process, in the top-right corner |
| Stats | Each instrument of the `Magic.*` meters and the `System.Runtime` meter of .NET |
| Settings | The settings of each gem |
| View | `View: <key>` while a debug view shows ([Debug views](RENDERING.md#debug-views)) |

- In a Debug build, the counter shows from the start. In other builds, its key shows it.
- The counter line is the first line of the debug text. The view line comes under it. While a load of the world runs,
  two lines come under them: what it loads, and, indented, what it does now. `World.Loading` gives them.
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

A reference view is a fixed camera in a domain of the samples, with hours and named points, where Magic's light is
measured against a render of the same scene in Blender Cycles. The views are in `tools/Scripts/ReferenceViews.json`, and
the limits of the rows are in `tools/Scripts/VisualTests.json`. This section tells how the tools work and how to read
what they write. The rules for what a right picture is are in the [rendering skill](skills/rendering/SKILL.md).

### The scene and the references

The Blender add-on in `tools/Blender/magic_domain` builds the scene from the files that Magic loads
([its README](../tools/Blender/README.md)). The two scenes are thus the same scene, and a difference between the
two pictures is a fault in one of them, or one of the [gaps of the reference](#gaps-of-the-reference).

`tools/Reference/BuildScene.py` renders a view with the add-on, and writes a linear HDR EXR with the mask that keeps
the sky out of the numbers. Cycles' own settings are data: the script takes them by name with `--settings`, or in a
`settings` key of a job.

`tools/Scripts/UpdateReferences.ps1` is the one script that runs Cycles. It renders the reference of each view and
hour and stores it in the repository ([Tools](TOOLS.md#updatereferencesps1)):

| Where | What |
| --- | --- |
| `tools/Reference/References/<view>-<hour>.exr` | The light of the reference, half floats, with its mask beside it |
| `tools/Reference/References/<view>-<hour>-passes.exr` | With `-Passes`: Cycles' light, colour and normal passes of the same render, which the term rows compare with |
| `tools/Reference/References/<view>-glass.png` | Where the camera sees glass first, white, which the term rows leave out. Of the view alone, as the mask is |
| `tools/Reference/References/manifest.json` | The hash of what each reference was rendered from, and the pose it was rendered at |
| `tools/Reference/Previews/<view>-<hour>-cycles.jpg` | The reference as a photograph, which the docs show |

- Run `UpdateReferences.ps1` by hand after a change to the scene: the materials, the models, the lights, the camera
  of a view, the hours, or the modules of the add-on that build the scene. The script finds the references that
  are stale.
- Raise `PICTURE_VERSION` in `BuildScene.py` with each change to that file that can change a rendered picture. A
  change that only writes more beside the picture, such as a mask, keeps the version. `UpdateReferences.ps1 -Masks`
  then writes the masks with no render.
- Magic finds the entity that poses the camera of a view by its tag, and the Blender scene gets the pose that Magic
  found. The two cameras thus stand in the same place ([Add a view or a point](#add-a-view-or-a-point)).
- A tool reads the scene from the engine, not from the asset files. The commands that print what the engine knows
  are in [the rendering values](skills/rendering/VALUES.md#the-engines-own-commands).

These modules of the add-on still hold a copy of a rule of the engine's, which the engine can move away from. Read
the engine's own code before you trust one of them, and replace the copy with a command where you can:

- `domain.py` and `project.py`: the prefabs of a domain, their records and the places they put an entity.
- `materials.py` and `meshes.py`: a material's maps and values, and the planar texture coordinates of a mesh
  without them.
- `lights.py`: a lamp's reach from its intensity, and the transmittance of the air.

### Run the visual tests

Run the visual tests only when the user asks for them in the chat. The options of the script, its defaults and how
its loads share the machine are in [Tools](TOOLS.md#visualtestsps1).

1. Install Blender 5.3 or later. The tools look for it at the path in `Get-BlenderPath` of
   `tools/Scripts/ReferenceLib.ps1`. Give another path with `-Blender`.
2. Install the packages that the reference tools need into Blender's own Python:
   `"<Blender>/python/bin/python.exe" -m pip install -r tools/Reference/requirements.txt`.
3. Run `tools/Scripts/VisualTests.ps1`. Without `-View` it runs each view, and without `-Hour` each hour of a view.
   It prints PASS or FAIL for each row against the limits.
4. Read the paths that it prints. Open the report page, then look at each picture at full size.

What a run does:

- It renders no reference. A reference that is not there, or that was rendered from a scene that has moved on, ends
  the run before Magic starts, and the message names what to render again. `-Stale` compares with a reference that
  the scene has moved on from. The table of that view then says STALE.
- It holds the day at the hour with `set Day.Hour`, so each `DayCycle` keeps the sun at the hour and the moon
  opposite it.
- Before each view, it sends `flush`. This clears each history that a renderer keeps, so no view carries light over
  from the view before. It opens the domain of a view only when the load does not hold that domain. The world is
  thus not made again between two views of one domain: what a view changes in the world stays for the next view.
- Its window has the size of `picture` in `VisualTests.json`, which is the size of the references. A run on any
  display thus measures the same picture.

`tools/Reference/Probe.py` prints the light of an EXR or a PFM at a pixel, over a region or at a named point of a
view, in nits, with no Blender scene. Run it with Blender's own `python.exe`. `--pass` reads one pass of a passes file.

### Read a run

Each run keeps its own folder, `Screenshots/Reference/<date>-<time>-<commit>` beside Magic, with `-changed` after the
commit when the checkout held edits:

- `report.html` is the report page of the whole run. Open it first: it holds the table and the pictures of each view
  and hour, the failing rows first.
- `rows.json` holds each row of the run ([JudgeVisualTests.ps1](TOOLS.md#judgevisualtestsps1)).
- `<view>-<hour>` holds Magic's still frames, the pictures, the crops and the measurements of that view and hour.
  The run deletes its other frames when it has measured them.

Before it measures, the comparison divides Magic's light by the median patch ratio of the view and hour. This median
is Magic's exposure against Cycles. All the rows, the maps and the crops after it read this relative light, so the
rows judge contrast, not brightness (rule 9 of the [rendering skill](skills/rendering/SKILL.md)).

| Row | What it is |
| --- | --- |
| `patch ratio median`, `indirect ratio median` | The two medians before the division. Information only: they have no limit and never fail |
| `patch ratio 10th, relative`, `patch ratio 90th, relative` | The percentiles of the patch ratios over their median: the parts of the picture that are darker or brighter than the rest, against Cycles |
| `contrast` | The spread of Magic's patch light (the 90th percentile over the 10th) over the same spread of Cycles'. 1 is the same contrast. Under 1, Magic is flatter. Over 1, Magic is harsher |
| The `indirect` rows | The same for the indirect diffuse term, over its own median |
| `leak at <point>` | The light at a leak point above the ambient floor, absolute, in nits: a leak is light where there must be none, at any exposure |
| `leak at the brightest pixel` | The brightest pixel of the whole picture, in a view of leak points alone. It finds a leak of a few pixels between the points |
| `mean FLIP` | The mean of the FLIP map |
| The settle rows and the noise rows of a move | Only in a run with `-Tier Full` |
| `GPU time of a frame in ms` | Not in a run whose loads go at the same time. `-Serial` keeps it ([Tools](TOOLS.md#visualtestsps1)) |

- For the leak rows, each run turns off the ambient floor that follows the world's light, which the Cycles
  reference does not have, and sets a fixed, white floor ([The gems](RENDERING.md#the-gems)). A view of leak points
  alone, as the sealed room, runs with no floor, so its rows measure all the light. In each other view the floor is
  the `ambientFloor` of `scene` in `VisualTests.json`, and the row takes the whole floor away.
- A row whose limit key is not in the limits file prints "no limit yet" and fails nothing. A row with no limit key
  prints "information" and fails nothing.
- A row whose limit the file marks as a proposal prints "proposed": the tools set that limit, and only the user
  makes it final. The reason of each limit that the tools set from data is under `limitReasons` in the limits file.
- The term rows need the reference's passes (`UpdateReferences.ps1 -Passes`). Cycles counts the light of the sky as
  direct light, and Magic counts it with the indirect light. Where a surface sees the sky, Magic's indirect term
  thus holds more than the reference's. The rows do not take that out.
- Rows that pass do not make a picture right. The rules of the rendering skill judge the picture too.

Each picture but the ratio map and the FLIP map gets the exposure and the grade. `metrics.json` lists each crop with
its caption, under `pictures`.

| Picture | How to read it |
| --- | --- |
| `side.png` | All of Magic's picture on the left, as relative light, and all of the reference's on the right. Both get one exposure, from the reference's median, then the grade of `VisualTests.json`, then one AgX curve, so you compare their contrast, not their brightness. Look at each part of both: a fault can be anywhere in the view, not only at its points |
| `ratio.png` | The relative light over the reference's, before the exposure and the grade. Grey is the median ratio, red is brighter than the reference against the rest of the picture, and blue is darker. Full red is 8 times or more, and full blue an eighth or less. A thin line along an edge comes from the anti-aliasing, which is not the same in the two pictures: it is not a fault |
| `flip.png` | NVIDIA's FLIP: the difference that a person sees between the two pictures, at the comparison's exposure. Black is no difference. The brighter a pixel is, the more a person sees there |
| `suspects/` | The patches where Magic's light and the reference's differ most, in both directions. Each is a crop of Magic beside the reference at the crop's own exposure, with its ratio map, so a dark leak shows |
| `terms/albedo/`, `terms/indirect/` | The same for Magic's albedo against Cycles' Diffuse Color, and for Magic's `IndirectDiffuse` view against Cycles' Diffuse Indirect. Both are the light that a white diffuse surface reflects. The view's mask of the glass leaves out the pixels seen through glass. The albedo is compared only where Cycles' Diffuse Color holds a colour: it is black on a metal and on a part that only glows |
| `normal-angle.png` | The angle between the two pictures' normals |
| `flicker/` | The patches that move most over the still frames, at twice the size |
| `grain/` | The patches with the most fine detail of light over albedo that the reference does not have, on flat surfaces, at twice the size |

### The verdict against a control

- `-Against <the folder of a run>` compares each row with that control run: a run of the merge target's code on this
  machine. A run without it prints no verdict.
- WORSE means that the row moved away from its limit by more than the larger of its tolerance and the control's
  spread. BETTER means that it moved towards its limit by that much, and SAME that it moved less. A row with no
  limit gets no verdict. The tolerances are in `tools/Scripts/VisualTests.json`.
- `-Repeat <n>` runs each view and hour n times and prints the spread of each row. It is for the control: a control
  from `-Repeat 3` has a spread for each row. A run of more than one time gets no verdict against a control.
- The command ends with 0 when each row passes, 2 when rows fail but none is WORSE, and 1 when a row is WORSE or
  the run broke.

### Gaps of the reference

These cannot be the same in the two pictures, so a difference there can come from the tool. The reason of each is at
the top of `tools/Blender/magic_domain/__init__.py`:

- The disc of the sun and of the moon: Magic draws it, and the tool does not.
- The colour and the brightness of the sky.
- The light of the sun through the air: the tool dims the sun lamp by the transmittance of the air, and Magic does
  not.
- A point light near its bulb.
- The reach and the shadow of a rect light.
- The soft edge of a shadow: Magic draws shadow maps, and Cycles traces each shadow.
- The shadow of a pane of glass: the pane of the tool dims the light behind it. A material of Magic that is not
  opaque or masked casts no shadow, unless its `CastsShadows` says that it does.
- The flicker of the fire and the lantern: Cycles uses their set intensity. A run of the visual tests holds the two
  lights at that intensity (`scene` in `VisualTests.json`), so its pictures do not have this gap.
- An `Ambiance` and the effects of a `PostProcessing`, everywhere or in a `Volume`, such as a volume that keeps the
  light of the sky out: the tool builds none of them, so the fill light in such a volume differs.

A renderer, a point light or a rect light with `IsShadowless` casts no shadow in the tool, as in Magic.

The window glass is not one of these. The reference's grey frosted pane is what Magic's own `Glass` material asks
for, and Magic's clear pane is the one that differs.

### Add a view or a point

To add a view:

1. Add an entity named `ReferenceView.<Name>` with only a `Transform` and the tag `render-reference` to the
   `globals.global` of the domain. A positive pitch turns the camera down.
2. Add the view to `ReferenceViews.json`: its name, its project, that entity's name, its hours and its named
   points. The vertical field of view of each view is `fieldOfView` in `VisualTests.json`.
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
point that falls outside the picture at any of the three camera angles, or nearer to its edge than `pointMargin` in
`VisualTests.json`, ends the run before Magic starts.

To find the world position of a pixel:

1. Take a screenshot with the `Output.Depth` debug view.
2. Run `tools/Reference/Compare.py` with the view, its pose, `--pick <x> <y>` and `--depth <screenshot>`. If the run
   did not use the default of `View.DepthViewFar`, give the value with `--far`.

The view is linear from white at the camera to black at `View.DepthViewFar`, and a picture holds 256 steps of it.
Thus a smaller `View.DepthViewFar` gives a more accurate position.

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

The console command `query stats [category] --every <seconds>` of Core logs the instruments as text, each so many
seconds. It works with or without the debug tools gem. The line of a histogram gives its mean, its count each second,
its 99th percentile and its maximum. For example, `query stats gpu --every 30` logs the instruments with `gpu` in
their name. `query stats load` prints the load instruments, such as the time of each phase of an asset load and of a
world load, summed since the process started.
