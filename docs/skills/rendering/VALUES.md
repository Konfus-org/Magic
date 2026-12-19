# Rendering values

This file says where each value and each command of the [rendering skill](SKILL.md) is. The rules are in the skill.

## Engine invariants

Each row is true of Magic's renderer. To change one is the user's decision
([Verification loop](SKILL.md#verification-loop)).

| Invariant | Magic | Where |
| --- | --- | --- |
| Host | C#. Vulkan through Vortice.Vulkan. Slang through its C library, in process | `VulkanGraphics.csproj`, `Slang.cs` |
| Axes | Left-handed: +Y up, +X right, +Z forward. 1 unit is 1 m. Front faces are clockwise | `Transform.cs`, `VulkanPipelines.cs` |
| Matrices | Row vectors (System.Numerics). Slang compiles row-major | `ViewMatrices.cs`, `SlangWorker.cs` |
| Depth | Reverse-Z with no far plane: 1 at the near plane, 0 at infinity. `D32Sfloat`, `GreaterOrEqual`, a clear to 0 | `ViewStep.cs`, `DepthMode.cs` |
| API | Vulkan 1.3 or later, with `synchronization2` and dynamic rendering. No `VkRenderPass` | `VulkanDevice.cs` |
| Barriers | A pass declares what it reads and writes. The GPU provider puts in the barriers. Never write a barrier by hand | [Change the renderer](../../RENDERING.md#change-the-renderer) |
| Bindings | One bindless heap in set 0, and a push constant of 16 bytes. A shader reads each resource through a heap reference | `Core/Heap.slang`, `Core/Pass.slang` |
| Shared structs | Scalar buffer layout, the same bytes as a C# struct with `Pack = 4` | [Shader Standards](../../SHADER_STANDARDS.md) |
| Shaders | Profile `spirv_1_6`, entry point names kept, warnings as errors | `SlangWorker.cs` |
| Resources | A pass asks for each texture and buffer by name and description in each frame. The same description gives the same resource. A transient texture keeps no contents between frames | [Change the renderer](../../RENDERING.md#change-the-renderer) |

## Files

| Role | Where |
| --- | --- |
| The views file: each view's project, entity, hours and named points | `tools/Scripts/ReferenceViews.json` |
| The limits file: the limits, the tolerances, the frame counts, the waits and the values that a run holds still | `tools/Scripts/VisualTests.json` |
| The folder of a run ([Reference views](../../DEBUGGING.md#reference-views) says what it holds) | `Screenshots/Reference/<date>-<time>-<commit>` beside Magic |
| The references and their previews | `tools/Reference/References` and `tools/Reference/Previews` |
| Blender | The path in `Get-BlenderPath` of `tools/Scripts/ReferenceLib.ps1`, or the `-Blender` of a script |

## Views

The test scene is the Cabin domain of `samples/Samples.magic`. A view of another domain names it in the views file. The
console command `view` lists the views of the open domain. The hours and the points of each view are in the views file.
To add a view or a point, follow [Reference views](../../DEBUGGING.md#reference-views).

| Views | Where |
| --- | --- |
| `cabin-wall`, `cabin-room`, `cabin-door`, `cabin-ceiling`, `cabin-fireplace`, `cabin-lantern`, `cabin-walk` | Inside the cabin |
| `cabin-surfaces`, `cabin-surfaces-close` | Inside, at the table of the test surfaces, from a mirror to a rough one |
| `cabin-window-glow`, `cabin-outside` | Outside, at the cabin |
| `cabin-trees`, `mountains`, `tree-under` | The forest and the far geometry |
| `leak-room` | A sealed room in the open sun, in the LightLeaks domain. Its reference is black |
| `cave-mouth`, `cave-deep` | A tunnel that turns, so that the sky does not reach its end, in the LightLeaks domain |
| `volumes-rect-lights` | The light lab of the rect lights, in the Volumes domain |

## The look

| Value ([The reference](SKILL.md#the-reference) has the rule) | Where |
| --- | --- |
| The sky's light | `Brightness` of the `Sky` component in the `globals.global` of the domain. `query Sky.Brightness` prints it |
| The fire and the lantern | The cabin's prefab. A run holds them at `fireIntensity` and `lanternIntensity` of the limits file |
| The grade of the pictures | `grade` in the limits file. Magic's own window shows no grade |

## Commands

The time limit of each command is in the [timeouts skill](../timeouts/SKILL.md). The options of each script are in
its help and in [Tools](../../TOOLS.md).

| Role | Command |
| --- | --- |
| The visual tests and the control | `tools/Scripts/VisualTests.ps1` ([The visual tests](SKILL.md#the-visual-tests)) |
| The judging of a run again, with no run of Magic | `tools/Scripts/JudgeVisualTests.ps1 -Run <the folder of a run>` |
| The references | `tools/Scripts/UpdateReferences.ps1`, the one script that runs Cycles |
| The frame budget | `tools/Scripts/FrameBudget.ps1 -Configuration <configuration>` |
| A picture of a view | `tools/Scripts/Run.ps1 -Commands 'wait loaded', 'view <view>', 'wait 120', 'screenshot', 'wait 5s', 'exit'` |
| Magic's light before the exposure, as a PFM | The console command `screenshot --hdr`, in place of `screenshot` |
| The light at a point of a picture, in nits | `tools/Reference/Probe.py <picture> --point <name> --view <view> --hour <hour>`, with Blender's own `<Blender>/<version>/python/bin/python.exe` |
| The light at an hour | The console commands `set Day.Hour <hour>`, then `query Sky.Sun` |
| A RenderDoc capture of a view | `tools/Scripts/Capture.ps1 -View <view> -Hour <hour>`, then `tools/Scripts/ReadCapture.ps1 -Capture <file.rdc>` |

## The engine's own commands

A tool asks the engine with `query domain`, `query components`, `query asset`, `query Sky.Sun`,
`query Sky.Brightness` and `view`. The form of each, and what its JSON holds, is in
[Supported Commands and Options](../../CLI.md#supported-commands-and-options). Each `query` takes `--out <file>`.
Get the JSON from a headless run:

```powershell
tools/Scripts/Run.ps1 -Headless -Project samples/Samples.magic -Commands 'wait loaded', 'query domain --tags render-reference --out views.json', 'exit'
```

## Debug views and stage settings

The rules for a debug view are in [Agent rules](SKILL.md#agent-rules) of the skill. `query DebugViews.All` lists the
debug views. `set DebugViews.Shown <Owner.Name>` shows one in place of the picture, and `set DebugViews.Shown Final`
shows the picture again. What each view shows is in [Debug views](../../RENDERING.md#debug-views).

These settings turn off one stage. Set one with `set <setting> <off>`, or at the launch with
`-Configure <setting>=<off>`. `query settings` prints each setting.

| Setting | Off | What it turns off |
| --- | --- | --- |
| `ShadowMaps.MaxPointLightShadowMaps` | `0` | The shadows of the point lights and the rect lights |
| `ShadowMaps.MaxSpotLightShadowMaps` | `0` | The shadows of the spot lights |
| `Rendering.IsAmbientFloorLit` | `false` | The ambient floor that follows the world's light |
| `Rendering.AmbientFloor` | `0` | The fixed ambient floor, when the one that follows the world's light is off |
