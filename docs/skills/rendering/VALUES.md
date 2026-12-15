# Rendering values

The [rendering skill](SKILL.md) and its [fault list](FAULTS.md) use these values. The rules are in the skill.

- **The reference:** a render of the same scene in Blender Cycles. `tools/Reference/BuildScene.py` builds the scene
  from the files that Magic loads.
- **The test scene:** the Cabin domain of `samples/MountainCabin/MountainCabin.magic`. The view
  `volumes-rect-lights` is in the Volumes domain of the same project.

## Engine invariants

Each row is true of Magic's renderer. To change one is the user's decision
([Verification loop](SKILL.md#verification-loop)). The rules for shaders and the structs that they share with C# are
in [Shader Standards](../../SHADER_STANDARDS.md).

| Invariant | Magic | Evidence |
| --- | --- | --- |
| Host | C#. Vulkan through Vortice.Vulkan. Slang through its C library, in process | [VulkanGraphics.csproj:15](../../../src/Gems/VulkanGraphics/VulkanGraphics.csproj#L15), [Slang.cs:15](../../../src/Gems/SlangShaderCompiler/Slang.cs#L15) |
| Axes | Left-handed: +Y up, +X right, +Z forward. 1 unit is 1 m. Front faces are clockwise | [Transform.cs:6-10](../../../src/Core/Ecs/Components/Transform.cs#L6), [VulkanPipelines.cs:127](../../../src/Gems/VulkanGraphics/Pipelines/VulkanPipelines.cs#L127) |
| Matrices | Row vectors (System.Numerics). Slang compiles row-major | [ViewMatrices.cs:6](../../../src/Core/Graphics/Views/ViewMatrices.cs#L6), [SlangWorker.cs:140](../../../src/Gems/SlangShaderCompiler/SlangWorker.cs#L140) |
| Depth | Reverse-Z with no far plane: 1 at the near plane, 0 at infinity. `D32Sfloat`, `GreaterOrEqual`, a clear to 0 | [ViewStep.cs:256-257](../../../src/Core/Graphics/Views/ViewStep.cs#L256), [Prepass.cs:89](../../../src/Gems/Rendering/DeferredRendering/Prepass.cs#L89), [VulkanPipelines.cs:137](../../../src/Gems/VulkanGraphics/Pipelines/VulkanPipelines.cs#L137), [DepthMode.cs:7](../../../src/Core/Graphics/Api/DepthMode.cs#L7) |
| API | Vulkan 1.3 or later, with `synchronization2` and dynamic rendering. No `VkRenderPass` | [VulkanDevice.cs:434](../../../src/Gems/VulkanGraphics/Device/VulkanDevice.cs#L434), [VulkanDevice.cs:493-494](../../../src/Gems/VulkanGraphics/Device/VulkanDevice.cs#L493), [VulkanRecorder.cs:442](../../../src/Gems/VulkanGraphics/Frames/VulkanRecorder.cs#L442) |
| Barriers | A pass declares what it reads and writes. The GPU provider puts in the barriers from these uses. Never write a barrier by hand | [ComputePass.cs:11](../../../src/Core/Graphics/Graph/ComputePass.cs#L11), [GpuUse.cs:7](../../../src/Core/Graphics/Api/GpuUse.cs#L7) |
| Bindings | One bindless heap in set 0, and a push constant of 16 bytes. A shader reads each resource through a heap reference | [Heap.slang:18-23](../../../src/Core/Resources/Shaders/Core/Heap.slang#L18), [Pass.slang:15](../../../src/Core/Resources/Shaders/Core/Pass.slang#L15), [GpuConstants.cs:6](../../../src/Core/Graphics/Api/GpuConstants.cs#L6) |
| Shared structs | Scalar buffer layout, the same bytes as a C# struct with `Pack = 4`. Matrices row-major | [SlangWorker.cs:152](../../../src/Gems/SlangShaderCompiler/SlangWorker.cs#L152), [Heap.slang:6-7](../../../src/Core/Resources/Shaders/Core/Heap.slang#L6) |
| Shaders | Profile `spirv_1_6`, entry point names kept, warnings as errors | [SlangWorker.cs:129-143](../../../src/Gems/SlangShaderCompiler/SlangWorker.cs#L129) |
| Resources | A pass asks for each texture and buffer by name and description in each frame. The same description gives the same resource, so history carries over. A transient texture is the one exception: it keeps no contents between frames, and shares memory with other transient textures. A resource that no frame asks for is destroyed | [GpuResources.cs:16-17](../../../src/Core/Graphics/Resources/GpuResources.cs#L16) |

## Files

| Role | Here |
| --- | --- |
| The views file | `tools/Scripts/ReferenceViews.json`: each view's name, project, entity, hours and named world points, and its `domain` when that is not the domain that the project opens first |
| The limits file | `tools/Scripts/VisualTests.json`: the pass limits, the frame counts, the waits, Cycles' samples, and the values of the scene that a capture holds still |
| The previews folder | `tools/Reference/Previews`: `<view>-<hour>-cycles.jpg`, the reference of each view and hour as a photograph |
| The folder of a run | `Screenshots/Reference/<date>-<time>-<commit>` beside Magic: `report.html`, `rows.json`, and a folder for each view and hour with Magic's frames, the side-by-side picture, the ratio map, the FLIP map, the crops and the metrics |
| The control | The folder of a run of the merge target's code on this machine, which `-Against` compares with |
| The references | `tools/Reference/References`: `<view>-<hour>.exr`, its mask, its passes (`<view>-<hour>-passes.exr`) and `manifest.json`, which git keeps with Git LFS |
| The script that renders them | `tools/Scripts/UpdateReferences.ps1`, the one script that runs Cycles |
| Blender | `C:/Program Files (x86)/Steam/steamapps/common/Blender/blender.exe` |

## Views

Each view is posed by an entity named `ReferenceView.<Name>` with the tag `render-reference` in the `globals.prefab`
of the view's domain. That is the Cabin domain, or the domain that the view's `domain` field names. To add a view or
a point, follow [Reference views](../../DEBUGGING.md#reference-views).

| View | Hours | Points | Where |
| --- | --- | --- | --- |
| `cabin-wall` | 8, 12, 16, 22 | 11 | Inside, at the window wall |
| `cabin-window-glow` | 8, 12, 16, 22 | 5 | Outside, at a window |
| `cabin-room` | 8, 12, 16, 22 | 5 | Inside, over the carpet. It has a `strafe` and a `jump` of 1.5 m |
| `cabin-outside` | 8, 12, 16, 22 | 7 | Outside, at the door |
| `cabin-trees` | 8, 12, 16, 22 | 6 | In a gap at the clearing's edge, 40 m from the cabin, towards the forest |
| `cabin-surfaces` | 8, 12, 16, 22 | 6 | Inside, at the table that carries the test surfaces. It has a `strafe` of 1.5 m |
| `cabin-surfaces-close` | 12, 22 | 6 | Inside, 0.85 m from the table's surfaces |
| `cabin-lantern` | 12, 22 | 4 | Inside, 1 m from the lantern on the bench |
| `cabin-fireplace` | 8, 12, 16, 22 | 7 | Inside, over the table, looking down on the hearth and the seams of the chimney and the log wall |
| `leak-room` | 8, 12, 16, 22 | 16 | In a sealed room far out past the terrain's edge, in the open sun. Its roof slides off and back (`opening`): the run opens it, lets the sun in, shuts it, and measures a few seconds later. Each of its points states the light it may hold at most |
| `cabin-ceiling` | 12 | 4 | Inside, at the place of the spawn, turned 63 degrees up. Its points are on the ceiling boards beside and below the ridge |
| `cave-mouth` | 12, 22 | 5 | In the cave, a tunnel of stonework far from the cabin that turns 90 degrees. It looks out at the mouth from inside |
| `cave-deep` | 12, 22 | 5 | In the same cave, 2.5 m further in. It looks into the end past the turn, which the sky does not reach |
| `cabin-door` | 12 | 0 | Inside, 0.8 m from the place of `cabin-room`, turned the same way about the up axis and 8 degrees down |
| `cabin-walk` | 12 | 0 | Inside, 0.5 m from the spawn, turned as `cabin-outside`. Its `walk` starts 8 m behind it, about 0.5 m from the place of `cabin-outside`, and takes 24 frames in 4 seconds |
| `mountains` | 12 | 0 | At the place of `cabin-trees`, turned 20 degrees from it about the up axis |
| `tree-under` | 12 | 0 | 15 m from the place of `cabin-trees` and 4 m higher, turned 50 degrees up |
| `volumes-rect-lights` | 12, 22 | 3 | In the Volumes domain, in the open side of the booth of the rect lights, turned 15 degrees down |

The rows are in the order of the views file, which states the hours and the points of each view. The turns are at
6, 20, 120 and 360 degrees a second. The slow two show a trail and a shadow that swims, and the fast two show what a
mouse turn does. Each turn has the same limits, which are in the limits file.

`cabin-room` and `cabin-surfaces` also glide 1.5 m along the camera's own right axis in 2 seconds. This move
uncovers what nearer things hid, which a turn does not do.

A point of a view can be a leak point, which `"maxNits"` marks. Its leak is then a row of its own, which the
`leakNits` limit judges. The sealed room states one on each of its points: its reference is black, so the rows that
compare the two pictures mean nothing there, and the view is measured at its own pose alone.

## The look

The rule for these values is in [The look](SKILL.md#the-look) of the skill.

| Value | Where | In the cabin |
| --- | --- | --- |
| The sky's light | `Brightness` of the `Sky` in the domain's `globals.prefab` | 1.6, against 1 for the air itself |
| The fire | The cabin's prefab | 760 cd, a range of 16 m, the colour of 2700 K |
| The lantern | The cabin's prefab | 320 cd, a range of 12 m, the colour of 2600 K |
| The preview's grade | `grade` in the limits file | More saturation and contrast, warm highlights, cool shadows |

The sun and the moon take no part of this. Magic's own window shows no grade.

## Commands

The time limit of each command is in the [timeouts skill](../timeouts/SKILL.md).

| Role | Command |
| --- | --- |
| The visual tests | `tools/Scripts/VisualTests.ps1`, with a list in `-View` and in `-Hour` for part of the set, `-Tier Quick` for the fast tier, `-Against <control>` for the verdicts and `-Validate` for validation in the same run |
| The control | `tools/Scripts/VisualTests.ps1 -View <view> -Hour <hour> -Tier Quick -Repeat 3` on the merge target's code |
| The references | `tools/Scripts/UpdateReferences.ps1`, with `-View`, `-Hour`, `-Samples`, `-All`, `-Passes` and `-Masks` |
| The light at a point of a picture | `tools/Reference/Probe.py <picture> --point <name> --view <view> --hour <hour>`, with Blender's own `python.exe` |
| A RenderDoc capture of a view | `tools/Scripts/Capture.ps1 -View <view> -Hour <hour>`, then `tools/Scripts/ReadCapture.ps1 -Capture <file.rdc> -Ask actions\|textures\|pixel\|event` |
| The judging and the report page of a run | `tools/Scripts/JudgeVisualTests.ps1 -Run <the folder of a run>`, which `VisualTests.ps1` calls at the end of a run |
| The comparison of one view | `tools/Scripts/VisualTests.ps1 -View <view> -Hour <hour> -Tier Quick` |
| Magic's HDR picture | The console command `screenshot --hdr`, through `tools/Scripts/Screenshot.ps1` |
| The reference scene, every view and hour from one build of it | `tools/Reference/BuildScene.py --jobs <list of views and hours>`, through Blender |
| Cycles' own settings, by name | `tools/Reference/BuildScene.py --settings <JSON>`, or a `settings` key of a job |
| The light at an hour | The console commands `set Day.Hour <hour>`, then `query Sky.Sun` |
| The comparison | `tools/Reference/Compare.py`, through Blender: the ratio map, the side-by-side picture, the preview and the metrics |
| The world point of a pixel | `tools/Reference/Compare.py --view <view> --pose <7 numbers> --pick <x> <y> --depth <screenshot>` |
| The settle and the edge noise | `tools/Reference/MeasureDenoise.py --moves <list> --out <folder>` |

Run a Blender script as `blender.exe -b --python <script> -- <arguments>`, always with a time limit.

## The engine's own commands

The form of each command, and what its JSON holds, is in
[Supported Commands and Options](../../CLI.md#supported-commands-and-options).

| Command | Gives |
| --- | --- |
| `query domain [--names <name>...] [--tags <tag>...]` | The open domain as the engine resolves it, as one JSON object |
| `query components` | Each component type that the run knows, with each field's name, type and default, and the same for a material |
| `query asset <path>`, `query asset --id <id>` | An asset's id, path and type |
| `import <file>` | The id, the path and the type of a file as an asset. A file that the project holds already gets its `.meta` where it stands |
| `new asset <file>` | The id, the path and the type of a new asset file, with the values of Magic's default asset of its type |
| `query Sky.Sun` | The light that lights the frame: the direction towards it, its colour times its intensity in lux and what it is to the sky |
| `query Sky.Brightness` | What the sky's light is multiplied by |
| `view [<view>]` | Puts the camera at a reference view, as `view cabin-wall`. Alone, it lists the views |

A gem adds a subject of `query` or a command of its own with `[ConsoleQuery]` or `[ConsoleCommand]`
([Gems](../../GEMS.md)).

Each `query` takes `--out <file>`. Get the JSON from a headless run:

```powershell
tools/Scripts/Run.ps1 -Headless -Project samples/MountainCabin/MountainCabin.magic -Commands 'wait loaded', 'query domain --tags render-reference --out views.json', 'exit'
```

`query` and `set` reach one entity by its tag or by its id, never by its name, and a tag is case sensitive.

## Debug views and stage settings

The rules for a debug view are in [Agent rules](SKILL.md#agent-rules) of the skill.

Each rendering gem registers its own debug views with Core's `DebugViews`. `query DebugViews.All` lists them, and
`set DebugViews.Shown <Owner.Name>` shows one in place of the finished picture; `set DebugViews.Shown Final` shows the
picture again. The deferred renderer's views are `DeferredRendering.Albedo`, `Normal`, `Roughness`, `Metalness`,
`Occlusion`, `IndirectDiffuse`, `Emissive`, `Unlit`, `LightingOnly`, `LayerCount` and `Motion`. The views of the other
gems are `ShadowMaps.Cascades`, `ShadowMaps.SunVisibility`, `AmbientOcclusion.Raw`, `AmbientOcclusion.BentNormal`,
`SkyOcclusion.Visibility` and `ScreenSpaceReflections.Raw`. Core's output registers `Output.BannerFont` and
`Output.Depth`. What each view shows is in [Rendering](../../RENDERING.md#debug-views). `View.DepthViewFar` sets the
distance at which the `Output.Depth` view turns black. A setting's key starts with the category of its own member, or
with the category of its settings class when the member names none.

These settings turn off one stage, to measure each one alone. Set each with `set <value> <off>`, or at the launch with
`-Configure <value>=<off>`:

| Value | Off | What it turns off |
| --- | --- | --- |
| `ShadowMaps.MaxPointLightShadowMaps` | `0` | The shadows of the point lights |
| `ShadowMaps.MaxSpotLightShadowMaps` | `0` | The shadows of the spot lights |
| `Rendering.IsAmbientFloorLit` | `false` | The ambient floor that follows the world's light |
| `Rendering.AmbientFloor` | `0` | The fixed ambient floor, when the one that follows the world's light is off |
