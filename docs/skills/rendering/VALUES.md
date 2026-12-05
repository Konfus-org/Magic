# Rendering values

The [rendering skill](SKILL.md) and its [fault list](FAULTS.md) use these values. The rules are in the skill.

- **The reference:** a render of the same scene in Blender Cycles. `tools/Reference/BuildScene.py` builds the scene
  from the files that Magic loads.
- **The test scene:** the Cabin domain of `samples/MountainCabin/MountainCabin.magic`.

## Engine invariants

Each row is true of Magic's renderer. To change one is the user's decision
([Verification loop](SKILL.md#verification-loop)). The rules for shaders and the structs that they share with C# are
in [Shader Standards](../../SHADER_STANDARDS.md).

| Invariant | Magic | Evidence |
| --- | --- | --- |
| Host | C#. Vulkan through Vortice.Vulkan. Slang through its C library, in process | [VulkanGraphics.csproj:15](../../../src/Gems/VulkanGraphics/VulkanGraphics.csproj#L15), [Slang.cs:14](../../../src/Gems/SlangShaderCompiler/Slang.cs#L14) |
| Axes | Left-handed: +Y up, +X right, +Z forward. 1 unit is 1 m. Front faces are clockwise | [Transform.cs:6-10](../../../src/Core/Ecs/Components/Transform.cs#L6), [VulkanResources.cs:694](../../../src/Gems/VulkanGraphics/VulkanResources.cs#L694) |
| Matrices | Row vectors (System.Numerics). Slang compiles row-major | [Views.cs:48](../../../src/Gems/Rendering/ForwardRendering/Views.cs#L48), [ShaderCompiler.cs:650](../../../src/Gems/SlangShaderCompiler/ShaderCompiler.cs#L650) |
| Depth | Reverse-Z with no far plane: 1 at the near plane, 0 at infinity. `D32_SFLOAT`, `GREATER_OR_EQUAL`, a clear to 0 | [Views.cs:25](../../../src/Gems/Rendering/ForwardRendering/Views.cs#L25), [Passes.cs:74](../../../src/Gems/Rendering/ForwardRendering/Passes.cs#L74), [VulkanResources.cs:678](../../../src/Gems/VulkanGraphics/VulkanResources.cs#L678), [GpuCommands.cs:177](../../../src/Core/Graphics/GpuCommands.cs#L177) |
| API | Vulkan 1.3 or later, with `synchronization2` and dynamic rendering. No `VkRenderPass` | [VulkanDevice.cs:462](../../../src/Gems/VulkanGraphics/VulkanDevice.cs#L462), [VulkanDevice.cs:508-513](../../../src/Gems/VulkanGraphics/VulkanDevice.cs#L508), [VulkanRecorder.cs:449](../../../src/Gems/VulkanGraphics/VulkanRecorder.cs#L449) |
| Barriers | A pass declares what it reads and writes. The GPU provider puts in the barriers from these uses. Never write a barrier by hand | [ComputePass.cs:9](../../../src/Core/Graphics/ComputePass.cs#L9), [GpuCommands.cs:130](../../../src/Core/Graphics/GpuCommands.cs#L130) |
| Bindings | One bindless heap in set 0, and a push constant of 16 bytes. A shader reads each resource through a heap reference | [Heap.slang:18-26](../../../src/Resources/Shaders/Core/Heap.slang#L18), [Pass.slang:15](../../../src/Resources/Shaders/Core/Pass.slang#L15), [GpuCommands.cs:210](../../../src/Core/Graphics/GpuCommands.cs#L210) |
| Shared structs | Scalar buffer layout, the same bytes as a C# struct with `Pack = 4`. Matrices row-major | [ShaderCompiler.cs:662](../../../src/Gems/SlangShaderCompiler/ShaderCompiler.cs#L662), [Heap.slang:6-7](../../../src/Resources/Shaders/Core/Heap.slang#L6) |
| Shaders | Profile `spirv_1_6`, entry point names kept, warnings as errors | [ShaderCompiler.cs:639-653](../../../src/Gems/SlangShaderCompiler/ShaderCompiler.cs#L639) |
| Resources | A pass asks for each texture and buffer by name and description in each frame. The same description gives the same resource, so history carries over. A transient texture is the one exception: it keeps no contents between frames, and shares memory with other transient textures. A resource that no frame asks for is destroyed | [IGraphicsApi.cs:28-37](../../../src/Core/Graphics/IGraphicsApi.cs#L28) |
| Rays | Inline `RayQuery` alone: no ray tracing pipeline, no shader binding table. Rays are optional: check `GpuFeatures.HasRayQuery` before you build or trace. No gem traces rays now | [VulkanDevice.cs:460](../../../src/Gems/VulkanGraphics/VulkanDevice.cs#L460) |

## Files

| Role | Here |
| --- | --- |
| The views file | `tools/Scripts/ReferenceViews.json`: each view's name, project, entity, hours and named world points |
| The limits file | `tools/Scripts/VisualTests.json`: the pass limits, the frame counts, the waits, Cycles' samples, and the values of the scene that a capture holds still |
| The previews folder | `tools/Reference/Previews`: `<view>-<hour>-cycles.jpg`, the reference of each view and hour as a photograph |
| The folder of a run | `Screenshots/Reference/<date>-<time>-<commit>` beside Magic: `report.html`, `rows.json`, and a folder for each view and hour with Magic's frames, the side-by-side picture, the ratio map, the FLIP map, the crops and the metrics |
| The control | The folder of a run of the merge target's code on this machine, which `-Against` compares with |
| The references | `tools/Reference/References`: `<view>-<hour>.exr`, its mask, its passes (`<view>-<hour>-passes.exr`) and `manifest.json`, which git keeps with Git LFS |
| The script that renders them | `tools/Scripts/UpdateReferences.ps1`, the one script that runs Cycles |
| Blender | `C:/Program Files (x86)/Steam/steamapps/common/Blender/blender.exe` |

## Views

Each view is posed by an entity named `ReferenceView.<Name>` with the tag `render-reference` in the Cabin domain's
`globals.prefab`. To add a view or a point, follow [Reference views](../../DEBUGGING.md#reference-views).

| View | Where |
| --- | --- |
| `cabin-wall` | Inside, at the window wall |
| `cabin-window-glow` | Outside, at a window |
| `cabin-room` | Inside, over the carpet |
| `cabin-surfaces` | Inside, at the table that carries the test surfaces |
| `cabin-surfaces-close` | Inside, 0.85 m from the table's surfaces, at hours 12 and 22 |
| `cabin-lantern` | Inside, 1 m from the lantern on the bench, at hours 12 and 22 |
| `cabin-fireplace` | Inside, over the table, looking down on the hearth and the seams of the chimney and the log wall |
| `cabin-outside` | Outside, at the door |
| `cabin-trees` | In a gap at the clearing's edge, 40 m from the cabin, towards the forest |
| `leak-room` | In a sealed room far out past the terrain's edge, in the open sun. Its roof slides off and back: the run opens it, lets the sun in, shuts it, and measures a few seconds later. Each of its points states the light it may hold at most |

The hours are 8, 12, 16 and 22, or those that a view states. The turns are at 6, 20, 120 and 360 degrees a second.
The slow two show a trail and a shadow that swims, and the fast two show what a mouse turn does. Each turn has the
same limits, which are in the limits file.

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
| The light at an hour | The console commands `set Day.Hour <hour>`, then `query ForwardRendering.Sun` |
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
| `query ForwardRendering.Sun` | The light that lights the frame: the direction towards it, its lux above the air and what it is to the sky |
| `query ForwardRendering.SkyBrightness` | What the sky's light is multiplied by |
| `view [<view>]` | Puts the camera at a reference view, as `view cabin-wall`. Alone, it lists the views |

A gem adds a subject of `query` or a command of its own with `[ConsoleQuery]` or `[ConsoleCommand]`
([Gems](../../GEMS.md)).

Each `query` takes `--out <file>`. Get the JSON from a headless run:

```powershell
tools/Scripts/Run.ps1 -Headless -Project samples/MountainCabin/MountainCabin.magic -Commands 'wait loaded', 'query domain --tags render-reference --out views.json', 'exit'
```

`query` and `set` reach one entity by its tag or by its id, never by its name, and a tag is case sensitive.

## Debug views and switches

The rules for a debug view and a switch are in [Agent rules](SKILL.md#agent-rules) of the skill.

Each rendering gem registers its own debug views with Core's `DebugViews`. `query DebugViews.All` lists them, and
`set DebugViews.Shown <Owner.Name>` shows one in place of the finished picture; `set DebugViews.Shown Final` shows the
picture again. The forward renderer's views are `ForwardRendering.Albedo`, `Normal`, `Roughness`, `Metalness`,
`Occlusion`, `Emissive`, `Unlit`, `IndirectDiffuse`, `LightingOnly`, `Depth`, `Velocity` and `BannerFont`.
`ForwardRendering.DepthViewFar` sets the distance at which the `Depth` view turns black. A setting's key starts with
the category of its own member, or with the category of its settings class when the member names none.

These values turn off one stage, to measure each one alone. Set each with `set <value> <off>`, or at the launch with
`-Configure <value>=<off>`:

| Value | Off | What it turns off |
| --- | --- | --- |
| `ShadowMaps.IsSunPenumbraOn` | `false` | The penumbra of the sun's shadow that grows with the caster's distance |
| `SkyOcclusion.IsHorizonOn` | `false` | The part of the sky that a solid point sees. Off, a point under a cover sees no sky |
| `ShadowMaps.MaxPointLightShadowMaps` | `0` | The shadows of the point lights |
| `ShadowMaps.MaxSpotLightShadowMaps` | `0` | The shadows of the spot lights |
| `Rendering.ContactShadowSteps` | `0` | The sun's contact shadow |
| `Rendering.IsAmbientFloorAdapted` | `false` | The ambient floor that follows the eye's adaptation |
| `Rendering.AmbientFloor` | `0` | The fixed ambient floor, when the one that follows the eye is off |
| `GpuCulling.CullsCastersByReceivers` | `false` | The culling of shadow casters by the receivers in view |
