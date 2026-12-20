# Show Magic in the Wizard viewport

This tutorial makes Wizard show what a Magic camera draws. When you finish:

- Wizard starts Magic without a window, as the owner of Magic.
- Magic sends the picture of one camera target to Wizard each frame. A panel in Wizard shows it.
- Magic exits when Wizard stops, also when the debugger stops Wizard.

## How to use this tutorial

- **You write the simple code yourself.** For a simple file, the tutorial says what the file must do. A hidden block
  below it shows a version that works. Open it only to check your work.
- **The tutorial gives the complex code as snippets.** Each snippet has an explanation and its sources.
- **Brain teasers show the gaps of this design.** Each teaser has hints. The solutions are at the end, so you can try
  first.
- **Sources are numbered, as [S1].** The list is at the end. A source in Magic or Wizard is a file and a member.

> **Note:** The Magic parts of this tutorial follow Magic `dev` of 19 December 2026, after the split of rendering
> into Core layers. They were not built against it yet. The Wizard parts are the same as in the first version, which
> built with 0 errors against Wizard `main` of 24 November 2026. To see a diagram at full size, open
> `viewport-tutorial-diagrams.html`.

## What you build

You build **Bridge**, the gem that links Magic to its owner. In this tutorial, Bridge has one part: the frame stream.
Later, Bridge also holds Magic's MCP server (see "Later: the MCP server" at the end).

This diagram shows the parts that you add, and the parts that Magic already has.

```mermaid
flowchart TD
    Proc["Wizard: MagicProcess<br/>(Part 3)"]
    Core["Magic Host: App.Owner<br/>(already in Magic)"]
    View["Magic Core: RenderView.Target<br/>(Part 1.3)"]
    Pic["Magic rendering gems:<br/>the Picture of each view<br/>(already in Magic)"]
    Gem["Magic Bridge gem<br/>(Part 2)"]
    Ends["Wizard: MagicEndpoints<br/>and FrameRelay (Part 3)"]
    Page["Wizard viewport canvas<br/>(Part 4)"]
    Proc -- "starts with --owner" --> Core
    Core -- "/magic/owner" --> Ends
    View --> Gem
    Pic -- Picture --> Gem
    Gem -- "/magic/frames" --> Ends
    Ends -- "/viewport/frames" --> Page
```

### Why this design

Magic is a library that runs with or without Wizard, and Wizard references no engine code. Each choice keeps those two
rules.

| Choice | Why | What we did not choose |
|---|---|---|
| Wizard is the owner, and the only program that listens | Magic stays a client, so the engine has no server and no origin checks. There is one port to protect, in the program that already serves the page. | Magic listens. Then each game carries a server, also without an editor. |
| The owner is optional | Without `--owner`, Magic runs alone, as before. | An editor mode that is always on. |
| Magic exits when the connection to the owner closes | When a process ends, the OS closes its handles and file descriptors [S1][S2]. A socket is one of them, so Magic sees the close also after a crash or a stop from the debugger. | Wizard kills Magic when it closes. That code does not run after a crash. |
| The frames come from a gem, `Bridge` | Nothing in Magic is glued in. A project lists the gem only when an editor shows it. The same gem can later hold the MCP server. | Code in Core that each project carries. |
| The gem takes Core's `Picture` and `RenderView` | Core defines both, so the gem references only Core and works with each renderer that makes a `Picture`. | A reference to one renderer gem. |
| The gem draws the picture into its own 8-bit copy with a small shader | The textures of a `Picture` are made to be sampled, not copied (Part 1.2). A shader can read them, and the 8-bit sRGB target encodes the colour on the GPU. | A blit or a copy of the picture. Vulkan refuses a copy from an image without the copy source usage, also through `IGraphicsApi`. |
| The frames go over a WebSocket | ASP.NET Core and browsers support WebSockets with no NuGet package [S3]. The same code runs on Windows, macOS and Linux. | A shared GPU texture. It is faster, but each OS needs its own code. |
| The page gets the frames from Wizard, not from Magic | The page talks only to its own server, and Magic opens no port. | The page connects to Magic. Then Magic must listen and check origins. |

## Part 0: Before you start

1. Make sure that Magic builds: `dotnet build src/Magic.slnx` in the Magic repository.
2. Make sure that Wizard builds: `dotnet build src/Server/Wizard.Server.csproj` in the Wizard repository.
3. Find the full path of `Magic.exe`. After a Debug build, it is in `Build/bin/Debug/` in the Magic repository.
4. Find the full path of the project: `samples/Samples.magic`.

## Part 1: Read what Magic has, and add one member (Magic)

In 1.1 and 1.2 you change no code. Read these parts of Magic, because the gem uses them. In 1.3 you add one member to
Core.

### 1.1 The owner

This diagram shows how Magic watches its owner, and when it exits.

```mermaid
sequenceDiagram
    participant W as Owner (Wizard)
    participant C as Magic Host
    W->>C: open project --headless<br/>--owner Wizard port
    C->>C: log "Owned by Wizard"
    C->>W: connect to /magic/owner
    loop while the owner runs
        W-->>C: a message, each second
    end
    Note over W,C: the connection closes, or<br/>no message for 5 s
    C->>C: log "stopped sending"<br/>App.Exit()
```

| What | Where |
|---|---|
| `AppOwner(string Name, int Port)` and `App.Owner` | `src/Core/App.cs` |
| `AppOwnerLink.WatchAsync`, which exits Magic when the owner stops | `src/Host/AppOwnerLink.cs` |
| The `--owner <name> <port>` option | `src/Host/CommandLine/Cli.cs`, `ParseOwner` |
| The start of the watch, after the command line runs | `src/Host/Program.cs`, where it reads `app.Owner` |

Read `AppOwnerLink.WatchAsync` and answer these questions for yourself:

- Which 2 events end the receive loop? (A message of type `Close`, and an exception from the 5-second token.)
- Why does Magic connect to `127.0.0.1`, not to `localhost`? The Electron shell starts Wizard with
  `--urls http://127.0.0.1:0` (`src/Shell/main.js`, `startServer`). When Wizard runs from the `localhost` launch profile,
  Kestrel binds both the IPv4 and the IPv6 loopback [S4]. Thus `127.0.0.1` reaches Wizard in both cases.

> **Note:** `ConnectAsync` in `WatchAsync` has no timeout. If a program accepts the TCP connection but never answers
> the WebSocket handshake, Magic waits there. We saw this with a test owner that did not complete the handshake.

### 1.2 The picture of each view

This diagram shows how each camera becomes one `Picture`, and where Core shows it.

```mermaid
flowchart TD
    Cams["Cameras of the world"]
    Views["Core ViewStep:<br/>RenderViews, then one RenderView<br/>for each view"]
    Light["DeferredRendering:<br/>lights the view, makes the Picture"]
    Taa["TemporalAntiAliasing:<br/>resolves it, makes it again"]
    Post["PostProcessing:<br/>adds Display, makes it again"]
    Out["Core OutputStep:<br/>the view's render texture<br/>or its part of the window"]
    Gem["Bridge:<br/>takes the newest Picture"]
    Cams --> Views --> Light --> Taa --> Post
    Post --> Out
    Post --> Gem
```

- `Picture(GpuTexture Hdr, Size Size, GpuTexture? Display, OutputMode Mode)` is in
  `src/Core/Graphics/Output/Picture.cs`. `Display` is the tonemapped picture for the screen, linear, at the view's
  `OutputSize`. It is null when no gem made it, for example in a project without PostProcessing.
- More than one gem makes the `Picture`. A step that takes it and does not make it again gets the newest one
  (`src/Core/Graphics/Steps/RenderSteps.cs`, `GetMakers`; `docs/RENDERING.md`).
- `RenderView` is in `src/Core/Graphics/Views/RenderView.cs`. For the gem, these members are important:
  `OutputSize`, `RenderTexture` (a `GpuTexture`, none for the window), `Section` (the part of the window) and
  `CaptureOf` (set for a view that a gem asked for, such as a reflection probe face, which nobody sees).
- A step whose input takes `RenderView` runs one time for each view (`src/Core/Graphics/Steps/RenderViews.cs`).
- The textures of a `Picture` can only be read by a shader. PostProcessing makes `Display` with the usages `Storage`
  and `Sampled` (the default of `TextureDescription`), not `CopySource`. A blit, a copy or a readback of a texture
  needs `CopySource`. Vulkan refuses it without that usage, whichever layer records the command.
- Read `OutputStep` in `src/Core/Graphics/Output/OutputStep.cs`. The gem copies 2 of its patterns:
  - The show (`Render` with `ShowInputs`): a full-screen draw of Core's `EncodeOutputPixel` samples the picture and
    writes it into an `R8G8B8A8Srgb` texture. The gem draws its own pixel shader in the same way.
  - `SaveScreenshots` and `SaveAsync`: ask the render graph for a readback buffer, check `frame.LacksResource`, record
    `RenderGraph.ReadBack`, then wait for `RenderGraph.ReadBackAsync`.
- Gems do not call `IGraphicsApi`. They ask `RenderGraph` for each resource by its description, in each frame, and
  Core keeps it by name (`src/Core/Graphics/Api/IGraphicsApi.cs`, the remarks).

### 1.3 Add `RenderView.Target` (Core)

The gem must find the view of the camera target in its settings, a path such as `Textures/Monitor.rtex`. Today it
cannot. `RenderView.RenderTexture` is a `GpuTexture`, and the map from the asset to the texture (`GpuTextures`) is
internal to Core.

> **Note:** This is a change to the public API of Core. Get the maintainer's yes before you commit it.

Add one public property to `RenderView`, and set it in `ViewStep`:

1. In `src/Core/Graphics/Views/RenderView.cs`, add `using Magic.Media;` and this property after `RenderTexture`:

   ```csharp
       /// <summary>
       /// The render texture asset that the view draws into, or none for a view of the window.
       /// </summary>
       /// <remarks>
       /// A gem compares it with the handle of an asset path, for example to send the picture of one camera target.
       /// </remarks>
       public AssetHandle<RenderTexture> Target { get; init; }
   ```

2. In `src/Core/Graphics/Views/ViewStep.cs`, in the `new RenderView { … }` of the view step, add:

   ```csharp
               Target = target.Camera.Target.Texture,
   ```

   `ViewTarget` already holds the `Camera`. `CameraTarget.Texture` is `AssetHandle<RenderTexture>.None` for the window
   (`src/Core/Ecs/Components/Camera.cs`).

- **Why `init` and not `required`.** The other members of `RenderView` are `required`. A new `required` member breaks
  each other place that makes a `RenderView`. Today only `ViewStep` makes one, so `required` is also correct. Pick one
  and tell the maintainer.
- **The name `RenderTexture` in the type argument.** `RenderView` has a property named `RenderTexture`. In
  `AssetHandle<RenderTexture>`, C# looks up only types, so the name finds the asset class.

## Part 2: The Bridge gem (Magic)

The gem takes the `Picture` and the `RenderView` of each view. Core runs it after the last gem that makes the
`Picture` of that view. This diagram shows what the gem does with each view.

```mermaid
flowchart TD
    Start["Render: one view"]
    Owner{"App.Owner is set?"}
    Target{"View.Target is the<br/>StreamTarget, and not<br/>a capture view?"}
    First{"First view of<br/>this target this frame?"}
    Link{"Connection to<br/>the owner is open?"}
    Ask["Ask the graph for the copy,<br/>the readback buffer and the constants"]
    Busy{"A frame is<br/>on its way?"}
    Connect["Connect to /magic/frames<br/>at most each second"]
    Send["Draw into the 8-bit sRGB copy,<br/>read back, send one message"]
    Skip["Skip the view"]
    Start --> Owner
    Owner -- no --> Skip
    Owner -- yes --> Target
    Target -- no --> Skip
    Target -- yes --> First
    First -- no --> Skip
    First -- yes --> Link
    Link -- no --> Connect
    Link -- yes --> Ask
    Ask --> Busy
    Busy -- yes --> Skip
    Busy -- no --> Send
```

### 2.1 Write the project file

Write `src/Gems/Bridge/Bridge.csproj`. Use `src/Gems/Rendering/TemporalAntiAliasing/TemporalAntiAliasing.csproj` as
the model:

- Keep `EnableDynamicLoading`, the `Version` and the `Authors`. Write your own `Description`. Magic shows it when the gem
  starts.
- Keep 1 project reference, with `Private="false"`: `Magic.Core.csproj`. `Picture` and `RenderView` are in Core, so the
  gem needs no renderer gem. `Private="false"` stops the build from copying the DLL beside the gem, so the gem shares
  the types of the Magic that loads it.
- Add nothing for the shader. The build takes each file in the gem's `Resources/` folder as an asset of the gem
  (`Directory.Build.props`, `MagicResources`).

Then add the project to `src/Magic.slnx`, in the `/Gems/` folder.

<details><summary>A version that works</summary>

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <!-- A gem: Magic loads it from Gems/Bridge/Bridge.dll when a project lists Bridge. -->
  <PropertyGroup>
    <!-- Shown beside the gem as Magic starts it. -->
    <Description>Links Magic to its owner, such as an editor: it sends the finished picture of one camera target over a WebSocket.</Description>
    <Version>1.0.0</Version>
    <Authors>Konfus</Authors>
    <!-- Copies the gem's own NuGet dependencies next to it, where its load context finds them. -->
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>
  <ItemGroup>
    <!-- Built against, never copied: the gem uses the Magic it runs in, with its Picture and its RenderView. -->
    <ProjectReference Include="$(MagicRoot)src/Core/Magic.Core.csproj" Private="false" />
  </ItemGroup>
</Project>
```

</details>

### 2.2 Write the settings

Write `src/Gems/Bridge/BridgeSettings.cs`: a sealed class that implements `ISettings` (namespace `Magic.Projects`),
with one property, `string StreamTarget`, that is empty by default.

- Give the class `[Category("Bridge")]`. Magic reads the category of each settings class
  (`src/Core/Projects/Settings.cs`, the check of `CategoryAttribute`). The category is the start of each key, so the
  key is `Bridge.StreamTarget`.
- Magic makes the settings object with the saved values and the `--configure` values before it makes the gem. Thus the
  constructor of the gem sees the value from the command line.
- Write a doc comment on the class and on the property. Magic shows them as the help of the setting
  (`src/Core/Projects/ISettings.cs`).

<details><summary>A version that works</summary>

```csharp
using System.ComponentModel;
using Magic.Projects;

namespace Magic.Bridge;

/// <summary>
/// What the gem sends to the owner of Magic.
/// </summary>
[Category("Bridge")]
public sealed class BridgeSettings : ISettings
{
    /// <summary>
    /// The path of the render texture whose picture the gem sends, for example <c>Textures/Monitor.rtex</c>, or empty
    /// for the window. Magic reads it at the first frame.
    /// </summary>
    public string StreamTarget { get; set; } = string.Empty;
}
```

</details>

### 2.3 Write the entry point

Write `src/Gems/Bridge/EntryPoint.cs`: a sealed class `EntryPoint` that implements `IGem` and `IDisposable`.

- Its one public constructor takes `BridgeSettings`, `App` and `Assets`. Magic makes the gem through dependency
  injection and refuses a gem with more than one public constructor (`src/Core/Projects/GemRegistry.cs`).
- It takes no `IGraphicsApi`. Only Core calls it. The gem asks the `RenderGraph` for its resources (Part 1.2).
- It has 2 public properties: `Settings` and `Renderer`. Magic finds the parts of a gem from its public instance
  properties (`GemRegistry`, `GetProperties(BindingFlags.Public | BindingFlags.Instance)`). A `Renderer` property whose
  type implements `IRenderFrom<T>` becomes a render step.
- `Dispose` disposes the renderer part. Magic disposes a gem that implements `IDisposable` when it unloads the gem
  (`src/Core/Projects/Gems.cs`).

<details><summary>A version that works</summary>

```csharp
using Magic.Media;
using Magic.Projects;

namespace Magic.Bridge;

/// <summary>
/// The gem that links Magic to its owner: its <see cref="Renderer"/> sends the finished picture of the camera target in
/// its <see cref="Settings"/>.
/// </summary>
public sealed class EntryPoint(BridgeSettings settings, App app, Assets assets) : IGem, IDisposable
{
    public BridgeSettings Settings { get; } = settings;

    public Renderer Renderer { get; } = new(settings, app, assets);

    public void Dispose() => Renderer.Dispose();
}
```

</details>

### 2.4 Write the shader

The gem draws the picture into its copy with one pixel shader. Read [Shader Standards](SHADER_STANDARDS.md) first.

Write 3 files:

1. `src/Gems/Bridge/Resources/Bridge.slang`: the module `Bridge/Bridge`, with the struct
   `BridgeConstants` and the pixel shader `EncodeBridgePixel`. Use `EncodeOutputPixel` in
   `src/Core/Resources/Shaders/Core/Output.slang` as the model.
2. `src/Gems/Bridge/Resources/Bridge.slang.meta`: a new random 64-bit `id` and `"type": "Shader"`, as
   `Taa.slang.meta` of TemporalAntiAliasing has. The id must be unique in the project.
3. `src/Gems/Bridge/BridgeConstants.cs`: the C# twin of `BridgeConstants`. Use `TaaConstants.cs` of
   TemporalAntiAliasing as the model.

- **Name the pass for its job.** It encodes the picture for the owner, so it is `EncodeBridgePixel`, as Core's is
  `EncodeOutputPixel`.
- **The target encodes the colour.** The copy is `R8G8B8A8Srgb`. The GPU encodes the linear colour of the shader into
  sRGB as it writes, and clamps it to 0 to 1. Thus the shader returns the colour as it is, also for the picture in
  HDR.
- **Alpha 1.** A canvas mixes a pixel with the page by its alpha. The renderer can keep other data in alpha, so the
  shader returns an opaque pixel, as `EncodeOutputPixel` does.
- **The full-screen triangle is Core's.** `DrawShaders.CreateFullscreen` takes Core's `DrawFullscreenVertex` and your
  pixel shader (`src/Core/Graphics/Api/DrawShaders.cs`). Import `Magic.Core.Output` for its `FullscreenVaryings`.
- **The twin.** The C# struct is sequential with `Pack = 4`, holds the heap handles as `GpuTexture` and `GpuSampler`,
  and names the Slang struct and its module in its summary. Nothing checks that the two match, so change them
  together. Pad both to 16 bytes, as `OutputConstants` pads to 32.

<details><summary>A version that works</summary>

```slang
// The copy that the Bridge gem reads back: the picture of a view, encoded for the owner of Magic.
module "Bridge/Bridge";
import Magic.Core.Heap;
import Magic.Core.Output;
import Magic.Core.Pass;

// The twin of BridgeConstants in BridgeConstants.cs.
public struct BridgeConstants
{
    // The picture for the display, or the picture in HDR when no gem made one.
    public TextureRef source;
    public SamplerRef sampler;
    public uint pad0;
    public uint pad1;
}

// The picture, opaque. The R8G8B8A8Srgb target encodes the linear colour and clamps it.
[shader("pixel")]
public float4 EncodeBridgePixel(FullscreenVaryings in) : SV_Target0
{
    BridgeConstants constants = LoadConstants<BridgeConstants>();
    float4 source = constants.source.SampleLevel(constants.sampler, in.uv, 0.0);
    return float4(source.rgb, 1.0);
}
```

```json
{
    "id": <a new random 64-bit number>,
    "type": "Shader"
}
```

```csharp
using System.Runtime.InteropServices;
using Magic.Graphics.Api;

namespace Magic.Bridge;

/// <summary>
/// The twin of <c>BridgeConstants</c> in <c>Bridge/Bridge.slang</c>: the picture that the copy samples.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct BridgeConstants
{
    public GpuTexture Source;
    public GpuSampler Sampler;
    public uint Pad0;
    public uint Pad1;
}
```

</details>

### 2.5 Write the renderer part

`src/Gems/Bridge/Renderer.cs` has one public type for the input, and the renderer part:

```csharp
public readonly record struct BridgeInput(RenderView View, Picture Picture);

public sealed class Renderer(BridgeSettings settings, App app, Assets assets) : IRenderFrom<BridgeInput>, IDisposable
```

`BridgeInput` is a record of 2 outputs of other steps. No gem makes `BridgeInput` itself, so Core builds it from one
`RenderView` and the newest `Picture` (`src/Core/Graphics/Steps/IRender.cs`, `IRenderFrom<TInput>`). Core calls
`Render(in RenderFrame frame, RenderGraph graph, in BridgeInput input)` one time for each view.

**Write the start of `Render` yourself,** from the diagram of Part 2:

1. If `app.Owner` is null, return.
2. At the first frame, find the render texture: `assets.Find<RenderTexture>(settings.StreamTarget)`. If the path is
   not empty and no asset is found, log an error.
3. Skip the view if `input.View.CaptureOf` is not null, if `input.View.Target` is not the target, or if you already
   took a view in this frame. Keep the last `frame.Index` in a field to know this.
4. If the connection to the owner is not open, start a connection (snippet C) and return.

The rest is in 3 snippets.

#### Snippet A: ask for the resources, one frame at a time, then the draw and the readback

```csharp
        if (!graph.IsReady(frame, _encode.Vertex, _encode.Pixel))
            return;

        // The picture for the display when a gem made one, else the picture in HDR, which the copy clamps.
        GpuTexture picture = input.Picture.Display ?? input.Picture.Hdr;

        // The copy, the readback buffer and the constants are asked for in each frame that has a link, also while a
        // frame is on its way, so Core keeps them.
        Size size = view.OutputSize;
        GpuTexture copy = graph.GetTexture(
            frame,
            new TextureDescription(
                "Bridge copy",
                size.Width,
                size.Height,
                GpuFormat.R8G8B8A8Srgb,
                TextureUsages.ColorTarget | TextureUsages.CopySource
            )
        );
        GpuBuffer readback = graph.GetBuffer(
            frame,
            new BufferDescription("Bridge readback", (long)size.Width * size.Height * 4, BufferUsages.Readback)
        );
        GpuBuffer constants = graph.GetConstants(
            frame,
            "Bridge constants",
            new BridgeConstants { Source = picture, Sampler = graph.GetSampler(frame, Samplers.TrilinearClamp) }
        );
        if (frame.LacksResource || Interlocked.CompareExchange(ref _isSending, 1, 0) != 0)
            return;

        graph
            .Draw(
                "Bridge copy",
                _encode,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = copy, Load = TargetLoad.Discard }] },
                new GpuConstants(constants.Id),
                RenderStage.Cover
            )
            .Reads(picture, constants)
            .DrawTriangle(new Rectangle(Point.Empty, size));
        graph.ReadBack(copy, readback, RenderStage.Cover);
        SendAsync(graph, link, readback, size).FireAndForget();
```

- **Ask before the busy check.** Core keeps a resource by its name, and destroys it when no frame asks for it
  (`IGraphicsApi`, the remarks). The gem asks in each frame, so the buffer stays while `SendAsync` reads it.
- **`frame.LacksResource`.** An ask that fails returns none and tells the frame. A step reads the flag after its asks
  and before it records, and returns when it is true (`src/Core/Graphics/Steps/RenderFrame.cs`).
- **`Interlocked.CompareExchange(ref _isSending, 1, 0)`** sets the flag to 1 only if it is 0, as one atomic step. It
  returns the old value [S5]. If the old value is not 0, a frame is still on its way, and this view is skipped. Thus
  only one frame is in flight, with no lock on the render thread. `SendAsync` sets the flag back to 0 in its `finally`.
- **`graph.IsReady`.** The first ask starts to build the shaders. While they build, the gem sends nothing
  (`RenderGraph.IsReady`). TemporalAntiAliasing asks in the same way.
- **The draw into `R8G8B8A8Srgb`.** `Display` is linear and in 16-bit floats (PostProcessing makes it
  `R16G16B16A16Sfloat`). A canvas takes 8-bit RGBA in sRGB [S6]. The sRGB target encodes the colour on the GPU, as
  Core's output does. Thus the page needs no conversion. An `R8G8B8A8Unorm` target keeps the linear values, and the
  picture looks too dark.
- **The size.** `Display` is at the view's `OutputSize`. `Hdr` can be smaller, before a resolve. The full-screen
  triangle samples it over the whole copy, so the message always has the size that the view shows.
- **`Reads(picture, constants)`.** The graph orders the passes by what they declare. The draw reads the picture, so it
  runs after the gem that made it.
- **`RenderStage.Cover`.** It comes after `RenderStage.Output`, where Core shows the views. The stage only sets where
  the copy counts as recorded (`src/Core/Graphics/Graph/RenderStage.cs`).
- **`graph.ReadBack`** records a copy into the readback buffer. The CPU can read the buffer only after the frame
  finishes on the GPU (`RenderGraph.ReadBack`, `RenderGraph.ReadBackAsync`). That is why `SendAsync` waits.

#### Snippet B: send the frame when the GPU is done

```csharp
    private async Task SendAsync(RenderGraph graph, WebSocket link, GpuBuffer readback, Size size)
    {
        // The token is taken now, as the run can end and dispose its source while the frame is on its way.
        CancellationToken stopping = _stopping.Token;
        try
        {
            int pixelBytes = size.Width * size.Height * 4;
            Result<ReadOnlyMemory<byte>> pixels = await graph
                .ReadBackAsync(readback, 0, pixelBytes, stopping)
                .ConfigureAwait(false);
            if (!pixels.Ok)
            {
                Log.Warn($"The frame could not be read back: {pixels.Error}");

                return;
            }

            if (_message.Length != HeaderBytes + pixelBytes)
                _message = new byte[HeaderBytes + pixelBytes];

            BinaryPrimitives.WriteInt32LittleEndian(_message, size.Width);
            BinaryPrimitives.WriteInt32LittleEndian(_message.AsSpan(4), size.Height);
            pixels.Value.Span.CopyTo(_message.AsSpan(HeaderBytes));

            await link.SendAsync(_message, WebSocketMessageType.Binary, true, stopping).ConfigureAwait(false);
        }
        catch (WebSocketException)
        {
            // The owner closed the connection. The gem connects again at a later frame.
        }
        catch (OperationCanceledException)
        {
            // The gem is disposed.
        }
        finally
        {
            Volatile.Write(ref _isSending, 0);
        }
    }
```

- **`graph.ReadBackAsync` on another thread.** It passes the call to `IGraphicsApi.ReadBackAsync`, which any thread
  can call (`src/Core/Graphics/Api/IGraphicsApi.cs`).
- **One buffer for all frames.** A frame at 1280 × 720 is 3,686,408 bytes with its header. An object of 85,000 bytes
  or more goes on the large object heap. A large object is collected only in a generation 2 collection, and Microsoft
  recommends that you reuse large objects [S7]. The gem makes a new buffer only when the size changes. Only one send
  uses the buffer at a time, because of the flag in snippet A.
- **The header.** `BinaryPrimitives.WriteInt32LittleEndian` writes little-endian on each CPU. The page reads the same
  order with `DataView.getInt32(offset, true)`. Without `true`, `getInt32` reads big-endian [S8].
- **Raw pixels, not PNG.** A PNG encode costs CPU time each frame. The page puts raw RGBA into `ImageData` with no
  decode [S6].

#### Snippet C: connect, at most one time each second

```csharp
    private void Connect(int port)
    {
        long now = Environment.TickCount64;
        if (now < _nextTry || Interlocked.CompareExchange(ref _isConnecting, 1, 0) != 0)
            return;

        _nextTry = now + RetryMilliseconds;
        ConnectAsync(port, _stopping.Token).FireAndForget();
    }

    private async Task ConnectAsync(int port, CancellationToken stopping)
    {
        ClientWebSocket? link = new();
        try
        {
            await link.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/magic/frames"), stopping).ConfigureAwait(false);
            Interlocked.Exchange(ref _owner, link)?.Dispose();
            link = null;
        }
        catch (WebSocketException)
        {
            // The owner does not take frames now. The gem tries again at a later frame.
        }
        catch (OperationCanceledException)
        {
            // The gem is disposed.
        }
        finally
        {
            link?.Dispose();
            Volatile.Write(ref _isConnecting, 0);
        }
    }
```

- **At most one try each second.** Wizard can open its endpoints after Magic starts to draw. A try in each frame
  starts many connections each second.
- **`link = null` after the exchange.** The `finally` disposes the socket only when the connect failed. After a
  success, the field owns it.
- **The render thread reads `_owner` with `Volatile.Read`,** because a task on another thread writes it.

<details><summary>The full file that works</summary>

```csharp
using System.Buffers.Binary;
using System.Drawing;
using System.Net.WebSockets;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Gpu;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Bridge;

/// <summary>
/// What the frame stream takes for each view: the view, and its newest picture.
/// </summary>
public readonly record struct BridgeInput(RenderView View, Picture Picture);

/// <summary>
/// Sends the finished picture of one camera target to the owner of Magic, over a WebSocket to <c>/magic/frames</c> on
/// <see cref="AppOwner.Port"/>. A message is the width and the height as two little-endian 32-bit integers, then the
/// pixels: RGBA, 8 bits a channel in sRGB, opaque, top row first. The gem's shader draws the picture into an 8-bit
/// copy, which the gem reads back.
/// </summary>
/// <remarks>
/// It sends one view a frame: the first view of the target. While a frame is on its way, the stream skips the frames
/// that come after it. If Magic has no owner, the stream sends nothing.
/// </remarks>
public sealed class Renderer(BridgeSettings settings, App app, Assets assets) : IRenderFrom<BridgeInput>, IDisposable
{
    /// <summary>
    /// The width and the height before the pixels of a message.
    /// </summary>
    private const int HeaderBytes = 8;

    /// <summary>
    /// How long the stream waits between two tries to connect to the owner, in milliseconds.
    /// </summary>
    private const long RetryMilliseconds = 1000;

    private readonly CancellationTokenSource _stopping = new();

    /// <summary>
    /// The shaders that draw the picture into the 8-bit copy.
    /// </summary>
    private readonly DrawShaders _encode = DrawShaders.CreateFullscreen(assets, "Bridge/Bridge", "EncodeBridgePixel");

    /// <summary>
    /// The connection to the owner, or null before it is made. A task sets it, the render thread reads it.
    /// </summary>
    private ClientWebSocket? _owner;

    /// <summary>
    /// 1 while a task connects to the owner, else 0.
    /// </summary>
    private int _isConnecting;

    /// <summary>
    /// When the stream can next try to connect, as <see cref="Environment.TickCount64"/>.
    /// </summary>
    private long _nextTry;

    /// <summary>
    /// 1 while a frame is on its way to the owner, else 0.
    /// </summary>
    private int _isSending;

    private bool _hasReadTarget;

    /// <summary>
    /// The render texture to send, or none for the window.
    /// </summary>
    private AssetHandle<RenderTexture> _target;

    /// <summary>
    /// The frame that the stream last took a view of, so it takes one view a frame.
    /// </summary>
    private uint? _lastFrame;

    /// <summary>
    /// The message that <see cref="SendAsync"/> fills and sends. Only one send uses it at a time.
    /// </summary>
    private byte[] _message = [];

    public void Dispose()
    {
        _stopping.Cancel();
        Interlocked.Exchange(ref _owner, null)?.Dispose();
        _stopping.Dispose();
    }

    public void Render(in RenderFrame frame, RenderGraph graph, in BridgeInput input)
    {
        if (app.Owner is not { } owner)
            return;

        // The target is found one time, at the first frame. Brain teaser 1 finds it again when it changes.
        if (!_hasReadTarget)
        {
            _hasReadTarget = true;
            if (settings.StreamTarget.Length > 0)
            {
                _target = assets.Find<RenderTexture>(settings.StreamTarget);
                if (_target == AssetHandle<RenderTexture>.None)
                    Log.Error($"Bridge.StreamTarget {settings.StreamTarget} is no render texture, so no frames are sent.");
            }
        }

        if (settings.StreamTarget.Length > 0 && _target == AssetHandle<RenderTexture>.None)
            return;

        // A capture view, such as a face of a reflection probe, is not seen. The window can have more than one view,
        // for example in a split screen. The stream takes the first.
        RenderView view = input.View;
        if (view.CaptureOf is not null || view.Target != _target || _lastFrame == frame.Index)
            return;

        _lastFrame = frame.Index;
        if (Volatile.Read(ref _owner) is not { State: WebSocketState.Open } link)
        {
            Connect(owner.Port);

            return;
        }

        if (!graph.IsReady(frame, _encode.Vertex, _encode.Pixel))
            return;

        // The picture for the display when a gem made one, else the picture in HDR, which the copy clamps.
        GpuTexture picture = input.Picture.Display ?? input.Picture.Hdr;

        // The copy, the readback buffer and the constants are asked for in each frame that has a link, also while a
        // frame is on its way, so Core keeps them.
        Size size = view.OutputSize;
        GpuTexture copy = graph.GetTexture(
            frame,
            new TextureDescription(
                "Bridge copy",
                size.Width,
                size.Height,
                GpuFormat.R8G8B8A8Srgb,
                TextureUsages.ColorTarget | TextureUsages.CopySource
            )
        );
        GpuBuffer readback = graph.GetBuffer(
            frame,
            new BufferDescription("Bridge readback", (long)size.Width * size.Height * 4, BufferUsages.Readback)
        );
        GpuBuffer constants = graph.GetConstants(
            frame,
            "Bridge constants",
            new BridgeConstants { Source = picture, Sampler = graph.GetSampler(frame, Samplers.TrilinearClamp) }
        );
        if (frame.LacksResource || Interlocked.CompareExchange(ref _isSending, 1, 0) != 0)
            return;

        graph
            .Draw(
                "Bridge copy",
                _encode,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = copy, Load = TargetLoad.Discard }] },
                new GpuConstants(constants.Id),
                RenderStage.Cover
            )
            .Reads(picture, constants)
            .DrawTriangle(new Rectangle(Point.Empty, size));
        graph.ReadBack(copy, readback, RenderStage.Cover);
        SendAsync(graph, link, readback, size).FireAndForget();
    }

    /// <summary>
    /// Starts a connection to the owner, if no connection starts now and the last try was long enough ago.
    /// </summary>
    private void Connect(int port)
    {
        long now = Environment.TickCount64;
        if (now < _nextTry || Interlocked.CompareExchange(ref _isConnecting, 1, 0) != 0)
            return;

        _nextTry = now + RetryMilliseconds;
        ConnectAsync(port, _stopping.Token).FireAndForget();
    }

    private async Task ConnectAsync(int port, CancellationToken stopping)
    {
        ClientWebSocket? link = new();
        try
        {
            await link.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/magic/frames"), stopping).ConfigureAwait(false);
            Interlocked.Exchange(ref _owner, link)?.Dispose();
            link = null;
        }
        catch (WebSocketException)
        {
            // The owner does not take frames now. The stream tries again at a later frame.
        }
        catch (OperationCanceledException)
        {
            // The gem is disposed.
        }
        finally
        {
            link?.Dispose();
            Volatile.Write(ref _isConnecting, 0);
        }
    }

    /// <summary>
    /// Sends the frame in <paramref name="readback"/> to <paramref name="link"/> once the GPU has drawn it. Call it in
    /// the same frame as the readback.
    /// </summary>
    private async Task SendAsync(RenderGraph graph, WebSocket link, GpuBuffer readback, Size size)
    {
        // The token is taken now, as the run can end and dispose its source while the frame is on its way.
        CancellationToken stopping = _stopping.Token;
        try
        {
            int pixelBytes = size.Width * size.Height * 4;
            Result<ReadOnlyMemory<byte>> pixels = await graph
                .ReadBackAsync(readback, 0, pixelBytes, stopping)
                .ConfigureAwait(false);
            if (!pixels.Ok)
            {
                Log.Warn($"The frame could not be read back: {pixels.Error}");

                return;
            }

            if (_message.Length != HeaderBytes + pixelBytes)
                _message = new byte[HeaderBytes + pixelBytes];

            BinaryPrimitives.WriteInt32LittleEndian(_message, size.Width);
            BinaryPrimitives.WriteInt32LittleEndian(_message.AsSpan(4), size.Height);
            pixels.Value.Span.CopyTo(_message.AsSpan(HeaderBytes));

            await link.SendAsync(_message, WebSocketMessageType.Binary, true, stopping).ConfigureAwait(false);
        }
        catch (WebSocketException)
        {
            // The owner closed the connection. The stream connects again at a later frame.
        }
        catch (OperationCanceledException)
        {
            // The gem is disposed.
        }
        finally
        {
            Volatile.Write(ref _isSending, 0);
        }
    }
}
```

</details>

### 2.6 List the gem in the project

Add `"Bridge"` to the `gems` list of `samples/Samples.magic`, after `"PostProcessing"`. The order of the list does not
change which `Picture` the gem gets: it takes the newest. The place after PostProcessing only makes the list easy to
read.

### Checkpoint

1. Run `dotnet build src/Magic.slnx`, then `dotnet build samples`.

   Both show `Build succeeded` with 0 errors. `Build/bin/Debug/Gems/Bridge/Bridge.dll` is there.

2. Start Magic with an owner that does not run, from `Build/bin/Debug`:

   ```powershell
   .\Magic.exe open ..\..\..\samples\Samples.magic --headless --owner Test 5999
   ```

The log shows `Gem Bridge 1.0.0 by Konfus started`, then `Owned by Test on port 5999`, then
`Test can't be reached on port 5999, so Magic exits`.

### Brain teaser 1: the target can change, but the gem does not see it

The `set` command changes a setting while Magic runs. `Settings.Set` writes the new value into the same settings
object that the gem holds (`src/Core/Projects/Settings.cs`). Run `set Bridge.StreamTarget Textures/Monitor.rtex` in
Magic's console. The gem still sends the old target. Make the gem follow the new value.

- Hint 1: Where does the gem find the render texture, and how often?
- Hint 2: A string compare in each frame is cheap. A `Find` in each frame is not necessary.
- Hint 3: Magic has an attribute that restarts the run when a setting changes. Search `src/Core/Projects/` for it. What
  does a restart cost, compared with hint 2?

## Part 3: Wizard is the owner (Wizard)

Wizard listens on 3 WebSocket endpoints. This diagram shows who connects to each endpoint, and what goes on it.

```mermaid
flowchart TD
    Core["Magic Core"]
    Gem["Bridge gem"]
    Page["Viewport page"]
    Owner["/magic/owner<br/>Wizard sends 'running' each second"]
    Frames["/magic/frames<br/>Magic sends the frames"]
    Relay["FrameRelay"]
    View["/viewport/frames<br/>Wizard sends the same frames"]
    Core -- connects --> Owner
    Gem -- connects --> Frames
    Frames --> Relay
    Relay --> View
    Page -- connects --> View
```

### 3.1 Write the frame relay

Write `src/Server/Engine/FrameRelay.cs`: an internal sealed class with 2 methods.

- `ShowAsync(WebSocket viewport, CancellationToken stopping)` adds the viewport to a set, and receives from it until
  the page closes it. Then it removes the viewport. The page sends nothing, so the receive only waits for the close.
- `SendAsync(ReadOnlyMemory<byte> frame, CancellationToken stopping)` sends the frame to each viewport in turn. If a
  send throws `WebSocketException`, it removes that viewport.

Use `ConcurrentDictionary<WebSocket, byte>` as the set. Its enumerator is safe while other threads add and remove
items, but it is not a snapshot [S9]. A new viewport can get the frame of this turn, or the next one. Both are correct.

The relay sends to each viewport in turn, and Wizard reads the next frame from Magic only after that. Thus a slow page
slows only the frames, and the memory of Wizard stays the same.

> **Note:** Add `[SuppressMessage("Performance", "CA1812", ...)]`. The analyzer does not see that the host makes the
> class.

<details><summary>A version that works</summary>

```csharp
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net.WebSockets;

namespace Wizard.Engine;

/// <summary>
/// Passes each frame that Magic sends to each viewport that shows it.
/// </summary>
[SuppressMessage("Performance", "CA1812", Justification = "The host makes it, in Program.cs.")]
internal sealed class FrameRelay
{
    private readonly ConcurrentDictionary<WebSocket, byte> _viewports = new();

    /// <summary>
    /// Sends the frames to <paramref name="viewport"/> until the page closes the connection or Wizard stops.
    /// </summary>
    public async Task ShowAsync(WebSocket viewport, CancellationToken stopping)
    {
        _viewports[viewport] = 0;
        try
        {
            // The page sends nothing. The receive ends when the page closes the connection.
            byte[] ignored = new byte[16];
            while (
                (await viewport.ReceiveAsync(ignored, stopping).ConfigureAwait(false)).MessageType
                != WebSocketMessageType.Close
            ) { }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            _viewports.TryRemove(viewport, out _);
        }
    }

    /// <summary>
    /// Sends <paramref name="frame"/> to each viewport. Do not call it again before it completes.
    /// </summary>
    public async Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken stopping)
    {
        foreach (WebSocket viewport in _viewports.Keys)
        {
            try
            {
                await viewport.SendAsync(frame, WebSocketMessageType.Binary, true, stopping).ConfigureAwait(false);
            }
            catch (WebSocketException)
            {
                // The page is closed.
                _viewports.TryRemove(viewport, out _);
            }
        }
    }
}
```

</details>

### 3.2 Write the endpoints

`src/Server/Engine/MagicEndpoints.cs` maps the 3 endpoints. `UseWebSockets` must run before them [S3]:

```csharp
    public static void MapMagic(this WebApplication app)
    {
        app.UseWebSockets();
        app.Map("/magic/owner", OwnerAsync);
        app.Map("/magic/frames", FramesAsync);
        app.Map("/viewport/frames", ViewportAsync);
    }
```

**Write `OwnerAsync` and `ViewportAsync` yourself:**

- `OwnerAsync` sends a short text message each second until `IHostApplicationLifetime.ApplicationStopping` fires. When
  it stops, the connection closes, and Magic exits.
- `ViewportAsync` passes the WebSocket to `FrameRelay.ShowAsync`.

The 2 complex parts are snippets.

#### Snippet D: refuse web pages of other sites

```csharp
    private static async Task<WebSocket?> AcceptAsync(HttpContext context)
    {
        string? origin = context.Request.Headers.Origin;
        bool isLocal =
            string.IsNullOrEmpty(origin) || (Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) && uri.IsLoopback);
        if (!context.WebSockets.IsWebSocketRequest || !isLocal)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;

            return null;
        }

        return await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
    }
```

- **Why the check is necessary.** Browsers do not apply CORS to WebSockets. They send no preflight and ignore
  `Access-Control` headers [S3]. Thus each web page that you open can try to connect to `ws://127.0.0.1:<port>`.
  Browsers send the `Origin` header, and Microsoft tells you to check it [S3].
- **Why not `WebSocketOptions.AllowedOrigins`.** ASP.NET Core has that list [S3], but you must know each origin in
  advance. The Electron shell starts Wizard on port 0, so the OS picks the port [S4]. The origin of the page is known
  only after Wizard starts. A loopback check accepts each local port.
- **No `Origin` header is accepted.** Magic's `ClientWebSocket` sends none. A browser always sends one [S3].
- **Limit:** a program can fake the `Origin` header, so it is not authentication [S3]. It stops web pages only.
- **`AllowedHosts` is the second guard.** Wizard's `appsettings.json` allows only `localhost`, `127.0.0.1` and
  `[::1]`. Host filtering compares the `Host` header with that list [S10]. A DNS-rebinding page sends its own name in
  `Host`, and a check of the `Host` header against an allowed list stops it [S11].

#### Snippet E: receive one frame that comes in parts

```csharp
            // One frame at a time, as large as the largest frame so far.
            byte[] frame = new byte[1 << 20];
            try
            {
                while (true)
                {
                    int length = 0;
                    ValueWebSocketReceiveResult received;
                    do
                    {
                        if (length == frame.Length)
                            Array.Resize(ref frame, frame.Length * 2);

                        received = await magic.ReceiveAsync(frame.AsMemory(length), stopping).ConfigureAwait(false);
                        length += received.Count;
                    } while (!received.EndOfMessage);

                    if (received.MessageType == WebSocketMessageType.Close)
                        return;

                    await relay.SendAsync(frame.AsMemory(0, length), stopping).ConfigureAwait(false);
                }
            }
```

- **A message can come in parts.** A WebSocket message is one or more frames [S12]. One `ReceiveAsync` can return a
  part of a 3.7 MB message. The loop adds parts until `EndOfMessage` is true.
- **The buffer grows, then stays.** It starts at 1 MB and doubles when it is full. After the first frame, it is large
  enough, so no frame allocates.
- **The `Memory<byte>` overload** returns a `ValueTask<ValueWebSocketReceiveResult>` [S13], which does not allocate a
  result object for each part.
- **One receive at a time.** A `WebSocket` supports only one receive and one send in parallel [S13]. This loop is the
  only reader of Magic's socket.

<details><summary>The full file that works</summary>

```csharp
using System.Net.WebSockets;

namespace Wizard.Engine;

/// <summary>
/// The WebSocket endpoints that Magic and the viewport connect to.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>/magic/owner</c>: Magic's core connects here. Wizard sends a message each second, and Magic exits when the
/// messages stop.</item>
/// <item><c>/magic/frames</c>: Magic's <c>Bridge</c> gem connects here and sends the frames.</item>
/// <item><c>/viewport/frames</c>: the viewport page connects here and gets the frames.</item>
/// </list>
/// </remarks>
internal static class MagicEndpoints
{
    /// <summary>
    /// How often Wizard tells Magic that it still runs.
    /// </summary>
    private static readonly TimeSpan _heartbeat = TimeSpan.FromSeconds(1);

    private static readonly byte[] _running = "running"u8.ToArray();

    public static void MapMagic(this WebApplication app)
    {
        app.UseWebSockets();
        app.Map("/magic/owner", OwnerAsync);
        app.Map("/magic/frames", FramesAsync);
        app.Map("/viewport/frames", ViewportAsync);
    }

    private static async Task OwnerAsync(HttpContext context, IHostApplicationLifetime lifetime)
    {
        if (await AcceptAsync(context).ConfigureAwait(false) is not { } magic)
            return;

        using (magic)
        {
            CancellationToken stopping = lifetime.ApplicationStopping;
            try
            {
                while (!stopping.IsCancellationRequested)
                {
                    await magic.SendAsync(_running, WebSocketMessageType.Text, true, stopping).ConfigureAwait(false);
                    await Task.Delay(_heartbeat, stopping).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Wizard stops. The connection closes, and Magic exits.
            }
            catch (WebSocketException)
            {
                // Magic exited.
            }
        }
    }

    private static async Task FramesAsync(HttpContext context, FrameRelay relay, IHostApplicationLifetime lifetime)
    {
        if (await AcceptAsync(context).ConfigureAwait(false) is not { } magic)
            return;

        using (magic)
        {
            CancellationToken stopping = lifetime.ApplicationStopping;

            // One frame at a time, as large as the largest frame so far.
            byte[] frame = new byte[1 << 20];
            try
            {
                while (true)
                {
                    int length = 0;
                    ValueWebSocketReceiveResult received;
                    do
                    {
                        if (length == frame.Length)
                            Array.Resize(ref frame, frame.Length * 2);

                        received = await magic.ReceiveAsync(frame.AsMemory(length), stopping).ConfigureAwait(false);
                        length += received.Count;
                    } while (!received.EndOfMessage);

                    if (received.MessageType == WebSocketMessageType.Close)
                        return;

                    await relay.SendAsync(frame.AsMemory(0, length), stopping).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Wizard stops.
            }
            catch (WebSocketException)
            {
                // Magic exited.
            }
        }
    }

    private static async Task ViewportAsync(HttpContext context, FrameRelay relay, IHostApplicationLifetime lifetime)
    {
        if (await AcceptAsync(context).ConfigureAwait(false) is not { } viewport)
            return;

        using (viewport)
        {
            await relay.ShowAsync(viewport, lifetime.ApplicationStopping).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The WebSocket of the request, or null when the request is not a WebSocket or comes from a web page of another
    /// site. A program sends no origin. A page that Wizard shows has a loopback origin.
    /// </summary>
    private static async Task<WebSocket?> AcceptAsync(HttpContext context)
    {
        string? origin = context.Request.Headers.Origin;
        bool isLocal =
            string.IsNullOrEmpty(origin) || (Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) && uri.IsLoopback);
        if (!context.WebSockets.IsWebSocketRequest || !isLocal)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;

            return null;
        }

        return await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
    }
}
```

</details>

### 3.3 Start Magic

This diagram shows when Wizard starts and stops Magic.

```mermaid
sequenceDiagram
    participant H as Wizard host
    participant P as MagicProcess
    participant M as Magic.exe
    H->>P: StartAsync
    P->>H: wait for ApplicationStarted
    H->>P: Wizard listens
    P->>M: start: open project --headless<br/>--owner Wizard port
    Note over H: Wizard stops
    H->>P: StopAsync
    P->>M: wait up to 5 s
    alt Magic is still open
        P->>M: Kill
    end
```

`src/Server/Engine/MagicProcess.cs` is a hosted service, so the host starts and stops it with Wizard. **Write these
parts yourself:**

- Read `Magic:Executable`, `Magic:Project` and `Magic:Target` from `IConfiguration`. If one of the first 2 is empty,
  log a warning and start nothing.
- Build the command line with `ProcessStartInfo.ArgumentList`:
  `open <project> --headless --owner Wizard <port>`, then `--configure Bridge.StreamTarget=<target>` if a target is
  set. `ArgumentList` escapes each argument for you, so a path with spaces is safe [S14].
- Set `WorkingDirectory` to the folder of `Magic.exe`. Magic finds its gems and assets beside it.
- In `StopAsync`, wait up to 5 seconds for Magic to exit. If it is still open, call `Kill(entireProcessTree: true)`,
  which also stops the child processes of Magic [S15].
- Log with `[LoggerMessage]` methods on a `partial` class. The build refuses `LogWarning` and `LogInformation` calls
  (`CA1848` [S16]). The source generator removes boxing and temporary allocations [S17].

#### Snippet F: start Magic only after Wizard listens

```csharp
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Magic connects to Wizard as its owner, so it starts after Wizard listens.
        lifetime.ApplicationStarted.Register(Start);

        return Task.CompletedTask;
    }
```

```csharp
        // The port that Wizard listens on, which Magic connects to as its owner.
        string? address = server.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? listening))
        {
            LogNoAddress(logger);

            return;
        }
```

- **Why not in `StartAsync`.** The host starts hosted services before it is fully started. Magic connects to Wizard at
  once, and if Wizard does not listen yet, Magic exits. `ApplicationStarted` fires when the host has fully started
  [S18]. In our test, the log of Wizard showed the real port at that time.
- **Why the port comes from the server.** With port 0, Kestrel picks a free port, and `IServerAddressesFeature` gives
  the address that it bound [S4]. No other code knows the port before that.

<details><summary>The full file that works</summary>

```csharp
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Wizard.Engine;

/// <summary>
/// Starts Magic without a window on the project in the settings, as soon as Wizard listens. Wizard is the owner of
/// Magic, so Magic exits when Wizard stops.
/// </summary>
/// <remarks>
/// Set <c>Magic:Executable</c> to the path of <c>Magic.exe</c> and <c>Magic:Project</c> to the path of a
/// <c>.magic</c> file. If one of them is empty, Wizard starts without Magic. Set <c>Magic:Target</c> to the path of a
/// render texture in the project to show that camera target, or leave it empty to show the window.
/// </remarks>
[SuppressMessage("Performance", "CA1812", Justification = "The host makes it, in Program.cs.")]
internal sealed partial class MagicProcess(
    IConfiguration configuration,
    IServer server,
    IHostApplicationLifetime lifetime,
    ILogger<MagicProcess> logger
) : IHostedService, IDisposable
{
    /// <summary>
    /// How long Magic gets to exit after Wizard stops, before Wizard stops it.
    /// </summary>
    private static readonly TimeSpan _exitWait = TimeSpan.FromSeconds(5);

    private Process? _magic;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Magic connects to Wizard as its owner, so it starts after Wizard listens.
        lifetime.ApplicationStarted.Register(Start);

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_magic is not { HasExited: false } magic)
            return;

        // Magic exits when Wizard stops sending to it. If it does not exit in time, Wizard stops it.
        using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(_exitWait);
        try
        {
            await magic.WaitForExitAsync(wait.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            magic.Kill(entireProcessTree: true);
        }
    }

    public void Dispose() => _magic?.Dispose();

    private void Start()
    {
        string? executable = configuration["Magic:Executable"];
        string? project = configuration["Magic:Project"];
        string? target = configuration["Magic:Target"];
        if (string.IsNullOrEmpty(executable) || string.IsNullOrEmpty(project))
        {
            LogNotSet(logger);

            return;
        }

        // The port that Wizard listens on, which Magic connects to as its owner.
        string? address = server.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? listening))
        {
            LogNoAddress(logger);

            return;
        }

        ProcessStartInfo start = new(executable)
        {
            // Magic finds its gems and assets beside it.
            WorkingDirectory = Path.GetDirectoryName(executable),
        };
        start.ArgumentList.Add("open");
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("--headless");
        start.ArgumentList.Add("--owner");
        start.ArgumentList.Add("Wizard");
        start.ArgumentList.Add(listening.Port.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(target))
        {
            start.ArgumentList.Add("--configure");
            start.ArgumentList.Add($"Bridge.StreamTarget={target}");
        }

        _magic = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {executable}.");
        LogStarted(logger, project, listening.Port);
    }

    [LoggerMessage(LogLevel.Warning, "Magic:Executable or Magic:Project is not set, so Wizard does not start Magic.")]
    private static partial void LogNotSet(ILogger logger);

    [LoggerMessage(LogLevel.Error, "Wizard does not know the port it listens on, so it does not start Magic.")]
    private static partial void LogNoAddress(ILogger logger);

    [LoggerMessage(LogLevel.Information, "Started Magic on {Project}, owned by Wizard on port {Port}.")]
    private static partial void LogStarted(ILogger logger, string project, int port);
}
```

</details>

### 3.4 Register the services and the endpoints

In `src/Server/Program.cs`:

1. Add `using Wizard.Engine;`.
2. Register `MagicProcess` as a hosted service and `FrameRelay` as a singleton. The relay must be one object, because
   the endpoints of Magic and of the pages share it.
3. Call `app.MapMagic();` after `app.MapStaticAssets();`.

### 3.5 Give the paths

Make `src/Server/appsettings.Development.json` with a `Magic` section: `Executable`, `Project`, and an empty `Target`.
These paths are different on each computer. If you do not want them in git, add the file to `.gitignore`.

### Checkpoint

1. Build Wizard, and start the `Server` launch profile.

Wizard's log shows `Started Magic on ..., owned by Wizard on port <port>`. Magic's log shows
`Owned by Wizard on port <port>`.

### Brain teaser 2: Magic reads back frames that no one sees

Start Wizard and do not open a page. Magic still copies each frame from the GPU, and Wizard sends it to no viewport.
Make Magic stop the readback while no viewport is open, and start again when one opens.

- Hint 1: In snippet A, what does the gem do before the readback if it has no open connection?
- Hint 2: Snippet C tries again each second. Who can decide whether Magic is connected?
- Hint 3: The relay knows how many viewports it has. One property on it is enough.

### Brain teaser 3: a breakpoint in Wizard stops Magic

Put a breakpoint in Wizard, and stay on it for more than 5 seconds. Magic exits.

The debugger stops all threads of Wizard at a breakpoint, so `OwnerAsync` sends nothing. After 5 seconds of silence,
`AppOwnerLink` ends Magic. That is correct for a Wizard that hangs, but wrong for a Wizard that you debug.

- Hint 1: Which of the 2 exit events in `AppOwnerLink` still works when the debugger stops Wizard? Which still works
  after the debugger kills Wizard?
- Hint 2: Wizard can know that a debugger is attached [S19].
- Hint 3: `--owner` takes 2 values now. What can a third value carry?

## Part 4: The viewport shows the frames (Wizard)

This diagram shows the states of the viewport's connection.

```mermaid
stateDiagram-v2
    [*] --> Connect: component rendered
    Connect --> Show: connection open
    Show --> Show: frame: resize canvas,<br/>draw pixels
    Show --> Wait: connection closed
    Connect --> Wait: connection failed
    Wait --> Connect: after 500 ms
    Show --> [*]: component disposed
    Wait --> [*]: component disposed
```

### 4.1 Snippet G: draw the frames

Write `src/Server/Components/Viewport.razor.js`, a JavaScript module with one exported function,
`show(canvas)`. It returns an object with a `close()` method. This is the part that draws:

```js
    socket = new WebSocket(address);
    socket.binaryType = 'arraybuffer';
    socket.onmessage = event => {
      const header = new DataView(event.data, 0, 8);
      const width = header.getInt32(0, true);
      const height = header.getInt32(4, true);
      if (canvas.width !== width || canvas.height !== height) {
        canvas.width = width;
        canvas.height = height;
      }

      const pixels = new Uint8ClampedArray(event.data, 8, width * height * 4);
      context.putImageData(new ImageData(pixels, width, height), 0, 0);
    };
```

- **`binaryType = 'arraybuffer'`.** The default is `blob` [S20]. A `Blob` must be read with another async call. An
  `ArrayBuffer` can go into a `DataView` at once.
- **`getInt32(…, true)`** reads little-endian, as snippet B writes [S8].
- **Resize only when the size changes.** A set of `canvas.width` clears the canvas and resets the context, also when
  the value does not change [S21].
- **`new Uint8ClampedArray(event.data, 8, …)`** is a view on the same buffer, after the header. It copies nothing.
  `ImageData` needs exactly `4 × width × height` RGBA bytes [S6].

**Write the rest yourself:** the address is `ws://${location.host}/viewport/frames`. When the socket closes, connect
again after 500 ms, unless `close()` was called. Wizard can restart, and Magic can start after the page.

<details><summary>The full file that works</summary>

```js
// Shows the frames that Magic sends to Wizard on the canvas. The page gets them from its own server. If the
// connection closes, it connects again, because Wizard can start again. A message is the width and the height as two
// little-endian 32-bit integers, then the pixels as RGBA.
export function show(canvas) {
  const address = `ws://${location.host}/viewport/frames`;
  const context = canvas.getContext('2d');
  let socket = null;
  let isClosed = false;

  function connect() {
    socket = new WebSocket(address);
    socket.binaryType = 'arraybuffer';
    socket.onmessage = event => {
      const header = new DataView(event.data, 0, 8);
      const width = header.getInt32(0, true);
      const height = header.getInt32(4, true);
      if (canvas.width !== width || canvas.height !== height) {
        canvas.width = width;
        canvas.height = height;
      }

      const pixels = new Uint8ClampedArray(event.data, 8, width * height * 4);
      context.putImageData(new ImageData(pixels, width, height), 0, 0);
    };
    socket.onclose = () => {
      if (!isClosed)
        setTimeout(connect, 500);
    };
  }

  connect();

  // The component calls close when it goes away.
  return {
    close() {
      isClosed = true;
      socket.close();
    },
  };
}
```

</details>

### 4.2 Snippet H: the component

`src/Server/Components/Viewport.razor` has one `<canvas>` with `@ref`, and imports the module:

```razor
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;

        _module = await JS.InvokeAsync<IJSObjectReference>("import", "./Components/Viewport.razor.js");
        _stream = await _module.InvokeAsync<IJSObjectReference>("show", _canvas);
    }
```

- **A `.razor.js` file beside the component** is a collocated module. Blazor serves it at the path of the component,
  and `import` loads it [S22]. A module does not add names to the global scope [S23].
- **`OnAfterRenderAsync`.** An `ElementReference` is set only after the component renders. Before that, the script
  gets `null` [S23].
- **`firstRender`** runs the import one time.

In `DisposeAsync`, call `close()`, then dispose both `IJSObjectReference` objects. Catch `JSDisconnectedException`:
when the page closes, the circuit is gone, and these calls throw [S23].

Give the canvas `width: 100%; height: 100%; object-fit: contain`. `contain` keeps the shape of the picture and adds bars
when the panel has a different shape [S24]. MDN lists `<canvas>` as a replaced element only in some cases [S25]. In
Electron, our test showed the bars, so it works there.

> **Note:** The component needs `@using Microsoft.JSInterop`, `@implements IAsyncDisposable` and
> `@inject IJSRuntime JS`.

<details><summary>The full file that works</summary>

```razor
@using Microsoft.JSInterop
@implements IAsyncDisposable
@inject IJSRuntime JS

@* Shows the frames that Magic sends to Wizard. The picture keeps its shape and fits the panel. *@
<canvas @ref="_canvas" style="display: block; width: 100%; height: 100%; object-fit: contain"></canvas>

@code {
    private ElementReference _canvas;

    private IJSObjectReference? _module;

    private IJSObjectReference? _stream;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;

        _module = await JS.InvokeAsync<IJSObjectReference>("import", "./Components/Viewport.razor.js");
        _stream = await _module.InvokeAsync<IJSObjectReference>("show", _canvas);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_stream is not null)
            {
                await _stream.InvokeVoidAsync("close");
                await _stream.DisposeAsync();
            }

            if (_module is not null)
                await _module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The page is closed, and its connection to Wizard closed with it.
        }
    }
}
```

</details>

### 4.3 Put the viewport on the page

In `src/Server/Components/Pages/Editor.razor`, put `<Viewport />` in a `div` with `height: 100vh`.

### Why the frames do not go through Blazor

Interactive server components use one SignalR connection, the circuit, for all UI events of the page [S26]. A frame of
3.7 MB on that connection comes before each UI update after it. A WebSocket of its own keeps the frames off the
circuit.

### Checkpoint

1. Press F5 on the `Wizard` launch profile.

The Wizard window opens. Magic shows its loading screen first, then the scene of the samples. The picture keeps its
shape and fits the window.

### Brain teaser 4: a split screen sends one view

Give 2 cameras of a domain the sections `Left` and `Right`. The viewport shows only the first view of the window.
Send the whole window.

- Hint 1: Core already makes one picture of all views of the window, for a screenshot. Find where in `OutputStep`.
- Hint 2: Each view knows its part of the window: `RenderView.Section`.
- Hint 3: The gem cannot know which view is the last: `RenderViews` is internal to Core. But a gem part can also
  implement `IRender`, which Core calls one time a frame, after every other step.

## Part 5: Check the owner

1. Start Wizard with F5, and wait for the scene.
2. Stop the debugger.

Magic's log shows `Wizard stopped sending, so Magic exits.`, and Magic exits in a few seconds. In our test, Magic
exited 1 to 3 seconds after Wizard was killed. In Task Manager, no `Magic.exe` stays open.

## Part 6: Commit

Make one commit for each part, in each repository. For example:

- Magic: `feat: add RenderView.Target, so a gem can find the view of a render texture`
- Magic: `feat: add the Bridge gem, which sends one camera target to the owner`
- Wizard: `feat: start Magic as its owner, and pass its frames to the viewports`
- Wizard: `feat: show Magic's frames in a viewport`

## Reference

### The message

Each frame on `/magic/frames` and `/viewport/frames` is one binary WebSocket message:

| Bytes | What they hold |
|---|---|
| 0 to 3 | The width, a little-endian 32-bit integer |
| 4 to 7 | The height, a little-endian 32-bit integer |
| 8 to the end | The pixels: RGBA, 8 bits a channel, opaque, top row first |

### Limits

- **The copy costs time.** Each frame goes from the GPU to the CPU, to Wizard, and then to the page: about 3.7 MB at
  1280 × 720. A shared GPU texture can replace the copy later, and the message does not change.
- **The connect of `AppOwnerLink` has no timeout** (Part 1.1).
- **The viewport only shows.** It does not send the mouse or the keys to Magic yet.
- **The copy is not the window.** The gem encodes `Display`, or `Hdr` clamped. Core's output also shows the debug views
  of depth, motion and raw values in their own modes (`OutputMode`). The gem shows them as colour.
- Brain teasers 1 to 4 are also limits until you solve them.

### If something is wrong

| Problem | Cause and fix |
|---|---|
| The log shows `Magic:Executable or Magic:Project is not set` | Make sure that `appsettings.Development.json` is in `src/Server/` and that the profile sets `ASPNETCORE_ENVIRONMENT` to `Development`. |
| Magic's log shows `Wizard can't be reached on port` | Magic started before Wizard listened. Make sure that `MagicProcess` starts Magic from `ApplicationStarted`. |
| The viewport stays dark | The project does not list `Bridge`, or no gem makes the `Picture`. Look for `Gem Bridge ... started` in Magic's log. |
| The viewport stays dark, and the log has no error | The shader of the gem does not build, so `graph.IsReady` stays false. Look in Magic's log for an error that names `Bridge/Bridge`. |
| The viewport shows only the loading screen | Magic still loads the project. The samples take some seconds. |
| Magic's log shows `Bridge.StreamTarget ... is no render texture` | `Magic:Target` is not the path of a `.rtex` file in the project. |

## Later: the MCP server

Bridge is the gem that links Magic to its owner. Later it also holds Magic's MCP server, so that an agent can drive
Magic through the editor. This tutorial does not design that part. Keep these points in mind when you add it:

- The owner stays the only program that listens. A new part of Bridge connects to it, as the frame stream does.
- Each part of Bridge is a public property of `EntryPoint`, as `Renderer` is. Magic finds the parts by their
  properties (`GemRegistry`).
- Each part has its own settings under the category `Bridge`.

## Solutions

Try the brain teasers first. Solutions 1 to 3 were built and run against the November version of the tutorial, as
each says. Their Magic parts are updated to today's names and paths, but not built again.

<details><summary>Solution 1: follow a change of the target</summary>

There are 2 correct answers.

**Answer A: `[RequireRestart]`.** Put `[RequireRestart]` on `StreamTarget` (`src/Core/Projects/RequireRestartAttribute.cs`).
A change then restarts the run, and Magic makes the gem again with the new value (`Settings.Set`). It is one line, but
a restart reloads the whole project.

**Answer B: compare the path each frame.** A string compare is cheap, and `Find` runs only when the path changes.
Replace the first-frame flag:

```diff
-    private bool _hasReadTarget;
+    /// <summary>
+    /// The path of <see cref="BridgeSettings.StreamTarget"/> that <see cref="_target"/> was found for, or null before
+    /// the first frame.
+    /// </summary>
+    private string? _readTarget;
```

```diff
-        // The target is found one time, at the first frame. Brain teaser 1 finds it again when it changes.
-        if (!_hasReadTarget)
+        // The set command can change the target while Magic runs, so the path is compared each frame. The asset is
+        // found again only when the path changes.
+        string path = settings.StreamTarget;
+        if (!string.Equals(path, _readTarget, StringComparison.Ordinal))
         {
-            _hasReadTarget = true;
-            if (settings.StreamTarget.Length > 0)
-            {
-                _target = assets.Find<RenderTexture>(settings.StreamTarget);
-                if (_target == AssetHandle<RenderTexture>.None)
-                    Log.Error($"Bridge.StreamTarget {settings.StreamTarget} is no render texture, so no frames are sent.");
-            }
+            _readTarget = path;
+            _target = path.Length > 0 ? assets.Find<RenderTexture>(path) : AssetHandle<RenderTexture>.None;
+            if (path.Length > 0 && _target == AssetHandle<RenderTexture>.None)
+                Log.Error($"Bridge.StreamTarget {path} is no render texture, so no frames are sent.");
         }

-        if (settings.StreamTarget.Length > 0 && _target == AssetHandle<RenderTexture>.None)
+        if (path.Length > 0 && _target == AssetHandle<RenderTexture>.None)
             return;
```

Tested against the November version of the gem: it built, and the stream sent frames with it. The `set` command was
not run in the test.

</details>

<details><summary>Solution 2: stop the readback when no viewport is open</summary>

The gem already skips the readback when it has no open connection (snippet A comes after the connection check). So
Wizard only has to refuse Magic while no viewport is open, and close Magic's connection when the last one closes. The
gem tries again each second (snippet C), so frames start at most about one second after a viewport opens.

In `FrameRelay`:

```csharp
    /// <summary>
    /// Whether a viewport shows the frames now.
    /// </summary>
    public bool HasViewports => !_viewports.IsEmpty;
```

In `MagicEndpoints.FramesAsync`, before `AcceptAsync`:

```csharp
        // No page shows the frames, so Magic must not read them back. The gem tries again each second.
        if (!relay.HasViewports)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;

            return;
        }
```

And after `relay.SendAsync` in the loop:

```csharp
                    // The last page closed: close the link, so Magic stops the readback.
                    if (!relay.HasViewports)
                    {
                        await magic
                            .CloseAsync(WebSocketCloseStatus.NormalClosure, "No viewport", stopping)
                            .ConfigureAwait(false);

                        return;
                    }
```

A refused handshake makes `ClientWebSocket.ConnectAsync` throw `WebSocketException`, which snippet C catches.

Tested against the November version: with no page, Magic sent nothing. When a test page connected, frames came, and
Magic exited when
Wizard was killed.

</details>

<details><summary>Solution 3: keep Magic open at a breakpoint</summary>

A closed connection is the signal that matters: the OS closes it when Wizard ends for any reason [S1][S2], also when
the debugger kills Wizard. The silence limit only finds a Wizard that hangs. Under a debugger, a stop at a breakpoint
looks the same as a hang, so Wizard turns the silence limit off.

In Magic, `src/Core/App.cs` (the record) and `src/Host/AppOwnerLink.cs` (the silence):

```diff
-public sealed record AppOwner(string Name, int Port);
+/// <param name="SilenceSeconds">
+/// How long the owner can send nothing before Magic exits. 0: Magic exits only when the connection closes.
+/// </param>
+public sealed record AppOwner(string Name, int Port, int SilenceSeconds = 5);
```

```diff
-    /// <summary>
-    /// How long the owner can send nothing before Magic exits.
-    /// </summary>
-    private static readonly TimeSpan _silence = TimeSpan.FromSeconds(5);
-
```

```diff
-                using CancellationTokenSource silence = new(_silence);
+                // 0 seconds: only a closed connection ends Magic, for an owner that a debugger can pause.
+                using CancellationTokenSource silence = new(
+                    owner.SilenceSeconds > 0 ? TimeSpan.FromSeconds(owner.SilenceSeconds) : Timeout.InfiniteTimeSpan
+                );
```

In Magic, `src/Host/CommandLine/Cli.cs`, `ParseOwner`:

```diff
+            // A third value is the seconds of silence before Magic exits; 0 waits only for a closed connection.
+            int silence = 5;
             if (
-                values.Length == 2
+                values.Length is 2 or 3
                 && int.TryParse(values[1], CultureInfo.InvariantCulture, out int port)
                 && port is > 0 and <= ushort.MaxValue
+                && (
+                    values.Length == 2
+                    || (int.TryParse(values[2], CultureInfo.InvariantCulture, out silence) && silence >= 0)
+                )
             )
-                return new AppOwner(values[0], port);
+                return new AppOwner(values[0], port, silence);
```

In Wizard, `MagicProcess.Start`, after the port:

```csharp
        // A debugger pauses every thread of Wizard at a breakpoint. Then Magic waits only for a closed connection.
        if (Debugger.IsAttached)
            start.ArgumentList.Add("0");
```

Tested with a test owner that accepted the connection and sent nothing:

- With `--owner Fake 5390`, Magic exited after the silence.
- With `--owner Fake 5390 0`, Magic still ran after 15 seconds. When the owner closed the connection, Magic exited
  1.6 seconds later.

The stop at a real breakpoint was not tested.

</details>

<details><summary>Solution 4: send the whole split screen (a sketch, not built)</summary>

This is an outline, not tested code. It follows `ComposeWindow` in `OutputStep`.

1. In `Render`, take each view of the window (`View.Target` is none and `CaptureOf` is null), not only the first.
   Draw each into its own copy, as today. The copy has `CopySource`, so `graph.Blit(copy, whole, view.Section,
   RenderStage.Cover)` puts it in its part of one texture of the whole window, as `ComposeWindow` does.
2. The size of the copy is the union of the sections. `RenderViews.Window` has it, but it is internal. Find the size
   from the sections, or ask the maintainer to make it public.
3. Let `Renderer` also implement `IRender`. Core calls `IRender.Render` one time a frame, after every other step. There,
   read back the whole copy and send it, if a view drew into it this frame.
4. Keep the one-frame-in-flight flag from snippet A. Take it at the first view of the window, not in `IRender`.

Think about this: what does the gem send when the window has one view? The result must be the same as today.

</details>

## Sources

| Id | Source | What it supports |
|---|---|---|
| S1 | [Terminating a process — Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/procthread/terminating-a-process) | Windows closes the open handles of a process when it ends. |
| S2 | [_exit(2) — Linux manual page](https://man7.org/linux/man-pages/man2/_exit.2.html) | Linux closes the open file descriptors of a process when it ends. |
| S3 | [WebSockets support in ASP.NET Core — Microsoft Learn](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/websockets) | `UseWebSockets`, `AcceptWebSocketAsync`, no CORS for WebSockets, the `Origin` check, `AllowedOrigins`, a faked `Origin`. |
| S4 | [Configure endpoints for Kestrel — Microsoft Learn](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints) | `localhost` binds IPv4 and IPv6 loopback, port 0, `IServerAddressesFeature`. |
| S5 | [Interlocked.CompareExchange — .NET API](https://learn.microsoft.com/en-us/dotnet/api/system.threading.interlocked.compareexchange) | An atomic compare and exchange that returns the old value. |
| S6 | [ImageData() constructor — MDN](https://developer.mozilla.org/en-US/docs/Web/API/ImageData/ImageData) | RGBA, 8 bits a channel, length of `4 × width × height`. |
| S7 | [The large object heap on Windows systems — Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/large-object-heap) | 85,000 bytes, collection in generation 2, reuse of large objects. |
| S8 | [DataView.getInt32() — MDN](https://developer.mozilla.org/en-US/docs/Web/JavaScript/Reference/Global_Objects/DataView/getInt32) | Big-endian unless `littleEndian` is true. |
| S9 | [ConcurrentDictionary.GetEnumerator — .NET API](https://learn.microsoft.com/en-us/dotnet/api/system.collections.concurrent.concurrentdictionary-2.getenumerator) | Safe with concurrent reads and writes, not a snapshot. |
| S10 | [Host filtering with Kestrel — Microsoft Learn](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/host-filtering) | `AllowedHosts` is compared with the `Host` header. |
| S11 | [Preventing DNS Rebinding Attacks — NCC Group, Singularity wiki](https://github.com/nccgroup/singularity/wiki/Preventing-DNS-Rebinding-Attacks) | A check of the `Host` header stops DNS rebinding. |
| S12 | [RFC 6455, The WebSocket Protocol, section 1.2](https://www.rfc-editor.org/rfc/rfc6455#section-1.2) | A message is one or more frames. |
| S13 | [WebSocket.ReceiveAsync — .NET API](https://learn.microsoft.com/en-us/dotnet/api/system.net.websockets.websocket.receiveasync) | The `Memory<byte>` overload, one receive and one send in parallel. |
| S14 | [ProcessStartInfo.ArgumentList — .NET API](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.processstartinfo.argumentlist) | `ArgumentList` escapes each argument. |
| S15 | [Process.Kill — .NET API](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.kill) | `Kill(true)` also stops the descendant processes. |
| S16 | [CA1848 — Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/fundamentals/code-analysis/quality-rules/ca1848) | Use the `LoggerMessage` pattern, not the extension methods. |
| S17 | [Compile-time logging source generation — Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/core/extensions/logger-message-generator) | No boxing, temporary allocations or copies. |
| S18 | [IHostApplicationLifetime.ApplicationStarted — .NET API](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.hosting.ihostapplicationlifetime.applicationstarted) | Fires when the host has fully started. |
| S19 | [Debugger.IsAttached — .NET API](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.debugger.isattached) | Whether a debugger is attached to the process. |
| S20 | [WebSocket.binaryType — MDN](https://developer.mozilla.org/en-US/docs/Web/API/WebSocket/binaryType) | `blob` by default, or `arraybuffer`. |
| S21 | [HTMLCanvasElement.width — MDN](https://developer.mozilla.org/en-US/docs/Web/API/HTMLCanvasElement/width) | A set of `width` clears the canvas, also to the same value. |
| S22 | [JavaScript location in ASP.NET Core Blazor apps — Microsoft Learn](https://learn.microsoft.com/en-us/aspnet/core/blazor/javascript-interoperability/location-of-javascript) | Collocated `.razor.js` files and their import path. |
| S23 | [Call JavaScript functions from .NET methods in Blazor — Microsoft Learn](https://learn.microsoft.com/en-us/aspnet/core/blazor/javascript-interoperability/call-javascript-from-dotnet) | `ElementReference` after render, JS isolation, `JSDisconnectedException`. |
| S24 | [object-fit — MDN](https://developer.mozilla.org/en-US/docs/Web/CSS/object-fit) | `contain` keeps the aspect ratio and adds bars. |
| S25 | [Replaced elements — MDN](https://developer.mozilla.org/en-US/docs/Glossary/Replaced_elements) | `<canvas>` is a replaced element only in some cases. |
| S26 | [ASP.NET Core Blazor SignalR guidance — Microsoft Learn](https://learn.microsoft.com/en-us/aspnet/core/blazor/fundamentals/signalr) | Interactive server components use one SignalR connection, the circuit. |
