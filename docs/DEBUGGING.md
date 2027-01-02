# Debugging

## Failures

When an asset or a part of the rendering fails, the frame is still drawn, and only the part that failed is missing.
The failure shows in the picture as a flashing color with text, and the log gets one error for it.

| Kind | Color | Pattern | Where it shows |
| --- | --- | --- | --- |
| Model | Teal | Solid | A cube of one metre in the place of the model |
| Material | Magenta | Solid | The mesh of the entity |
| Shader of a material | Purple | Solid | The mesh of the entity |
| Param of a material | Magenta | Stripes | The mesh of the entity, over its real surface |
| Texture | Amber | Stripes | The mesh of the entity, over its real surface |
| Render pass, resource or shader of a pass | Red | Solid | A line of the banner at the top of the window |

- Solid means that the whole thing failed. Stripes mean that one part failed.
- The log gets one error for each failure, in the first frame that it shows in. A run with `--fail-on-error` exits
  with code `2` at that error.
- With the `AssetWatcher` gem, a failed material, texture, model or shader loads again when its file changes.
- A file that is removed while Magic runs keeps what loaded from it. Its failure shows after the next restart.
- A failure reads nothing from disk, so it shows also when the asset folder is not there.

To take a picture of a failure, use `Screenshot.ps1` with `-AllowErrors` and `-Window`.

A gem that throws in `Update`, `FixedUpdate` or `LateUpdate` is logged with its error, and leaves those hooks for
the rest of the run.

### Report a failure from a gem

The render graph reports what a feature asks it for: a resource that was not made, a shader that did not build, and an
upload that has no room. A feature does not report these again.

A gem reports a failure of its own in its render feature, such as a material that it cannot draw:

1. Tell the frame that it failed, with a short constant text for the picture and the reason for the log.
2. Return from the feature for this frame. Do not record the passes that need what failed.
3. Try again in the next frame, and report again in each frame that still fails.

Do not stop the gem for the rest of the run, and do not log the failure yourself. The graph logs it one time. Core
runs a feature that threw again after a pause of a few seconds.

## Vulkan validation

The Khronos validation layer checks each Vulkan call of the GPU provider. The log gets one error for each error
that the layer finds, with the message ID in brackets.

- The layer is off by default in each build, because it costs frame time.
- `Rendering.Validation.Enabled` turns on the layer. `Rendering.Validation.Sync` also turns on sync validation, which
  finds hazards between GPU commands, such as a missing barrier. Each applies after a restart.
- The headless step of `Validate.ps1` turns on the layer, so each validation of a change runs with it.
- The layer comes with the Vulkan SDK. Without it, the gem logs a warning and does not validate. `query gpu` tells
  if the run validates.
- A headless run ends at the first error, so it shows only the first error that the layer finds.

```powershell
tools/Scripts/Run.ps1 -Headless -Configure 'Rendering.Validation.Sync=true' -Commands 'wait loaded', 'exit'
```

## RenderDoc capture

The CLI command `render-doc` writes the next frames to a RenderDoc capture file. It captures only when RenderDoc
started Magic, on Windows. Magic never loads RenderDoc itself. A headless run presents no frame, so it captures
nothing.

1. Install [RenderDoc](https://renderdoc.org).
2. List the RenderDoc gem in the gems of the project, as the samples do. Build Magic.
3. Start Magic from RenderDoc, with **Launch Application** or `renderdoccmd capture`.
4. When the frame that you want shows, type `render-doc` into the terminal of Magic.
5. Find the path of the capture file in the log, and open the file in RenderDoc.

An agent captures and reads a capture with `Capture.ps1` and `ReadCapture.ps1`. Their help gives the options.

- The pixel history of RenderDoc on Vulkan does not list a write from a compute shader. Use it on the textures that
  draws write.
- A texture that lives only in a frame is in the capture one time for each frame in flight, each under the same
  name. `ReadCapture.ps1` reads the one that the most events write, and says which.
- A shader that reads the bindless heap reads more than RenderDoc lists for an event.

| Fault | Read with `ReadCapture.ps1` |
| --- | --- |
| An object that does not show | The pixel history of a target of the prepass at the object. No draw is a culling or a missing instance. A rejected draw names the test that failed |
| A wrong color or light | The textures, then the pass that writes the term: its event and its targets |
| A shadow that does not fit | The passes of the shadow, and what each one writes |
| One pixel that is wrong | The pixel history of the picture and of the depth, then the passes after the event that last wrote it |

### When RenderDoc crashes

RenderDoc 1.47 can crash when its window starts, before it opens a capture. The cause is its setting "Enable python
debugging", which is on by default, when RenderDoc finds a debugpy on the machine. The capture and Magic are not the
cause.

1. In RenderDoc, open **Tools > Settings > Python**.
2. Clear **Enable python debugging (restart required)**.
3. Close RenderDoc.

## ImGuiDebugUI

Draws the debug UI with [Dear ImGui](https://github.com/ocornut/imgui). Provides `IDebugUI`. A gem or a script shows
a few words at a place in the world, lines at the right of the picture, and its own debug windows.

- In the `.magic` file of a project, list it with the GPU provider and the shader compiler.
- The UI draws over the window image. It is not in screenshots, and a headless run draws none.
- Text in the world shows only within 50 metres of a camera, and not in a render texture.
- A window does not go in another window. End a window before the next one begins.
- Without a gem that provides input, you cannot click or type in the UI.

## DebugTools

Shows the debug lines at the right of the picture: the frame rate with the memory, the debug view that shows, and
the step of a load of the world. It needs a gem that provides `IDebugUI`.

- In the `.magic` file of a project, list it after the gem of the debug UI, so that its lines are the first.
- The line of the frame rate does not show from the start. Its key shows it.
- `query Debug.Tools` gives the key, and `set Debug.Tools.IsFrameRateShown` shows or hides the line.
- The frame rate is that of the frames that the render thread draws.

## Viewpoints

A viewpoint is a fixed place of the camera in a domain of the samples, so that the pictures of two runs show the
same view. No test judges a picture: the user does, from the pictures before and after a change (the
[rendering skill](../tools/Agents/skills/rendering/SKILL.md)).

- A viewpoint is an entity with only a `Transform` and the tag `viewpoint`, in the globals of its domain. A
  positive pitch turns the camera down.
- `go-to <entity>` puts the camera at a viewpoint.
- `query domain --tags viewpoint` lists the viewpoints of the domain.

## Measuring

Core and each gem publish their measurements on their own `System.Diagnostics.Metrics` meter. A part of a gem takes
the run's `Metrics` and makes its meter with `metrics.CreateMeter("Magic.Gems.<Gem>")`, so that `query metrics` finds
it: it measures only its own run. Time is in seconds, and memory is in bytes.

- For a value of each frame, record a gauge each frame. Do not make an observable gauge.
- To time work, use a histogram of seconds. It does nothing while nothing listens.
- For a number that the OS keeps for the whole process, use an observable gauge.
- Core times the hooks of each gem and its own steps. A gem needs nothing more to show its CPU time.

`query metrics [category] --every <seconds>` logs the instruments as text, until the run ends.
