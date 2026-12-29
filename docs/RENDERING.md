# Rendering

The rendering gems draw the world into the window. Core makes the views and owns each resource of the GPU. A gem
records passes on the render graph, and Core orders them and runs them. The deferred renderer lights the opaque
surfaces of each view in one pass, and its glass as two layers over them. The other gems add parts of the picture.
A project lists the gems that it wants in its `.magic` file.

Core names no type, shader, stage or failure of a gem, so a project can replace each gem. A record or an image is in
the gem that makes it, and a gem that reads it references that gem. One exception: an input that an optional gem
fills is in the gem that reads it. A gem that is not listed leaves its records out, and the steps that take them as
optional inputs run without them.

```mermaid
flowchart LR
    Shadows[Shadow gems] --> DR[Deferred renderer]
    Sky[Sky gems] --> DR
    Detail[Detail and impostor gems] --> DR
    AO[Ambient occlusion] --> DR
    TAA[Anti-aliasing] --> DR
    Post[Post effects] --> DR
    DR --> Core
```

Each arrow is a reference. A second renderer brings its own records, and the gems that draw into it reference it.

## Steps

A render step is a method of the `Renderer` of a gem that takes records and gives a record. Start at `Renders` and
`RenderGraph`. The method has the form that fits the step:

| Form | The step |
| --- | --- |
| `Renders` | Takes nothing from other gems and makes nothing for them |
| `RendersFrom<TInput>` | Takes their output |
| `RendersInto<TOutput>` | Makes its own output |
| `Renders<TInput, TOutput>` | Does both |

`Register` names each step with one `Render` call, which gives the method: `static part => part.RenderLight`. An
input is one output of another gem, or a record of such outputs that the call builds from `StepInputs`. An output is
one type, made for the gems that take it.

- A step runs after the steps that make its inputs. A step that takes the views, or the output of such a step, runs
  one time for each view.
- An input with a nullable type is optional. Without the gem that makes it, the step runs without it.
- More than one step can give the same record, when each later one also takes it. Each reader gets the newest one,
  in the order of the project's gems. The picture and the caster views work this way, so each gem works without the
  other.
- A stage gives the order of the passes in a frame. Core names the stages of its own passes, and a gem names its
  stages between them.
- A gem can share a picture of the view through an image of Core, with no record between the steps. The first write
  sets the image, and each later write multiplies into it. A read with no writer gives the default.
- A step reads the settings of its gem directly. Core writes them one member at a time, so a frame can see one old
  member and one new member.
- `query <category>` lists the settings of a gem, and `set` changes one. The category of each rendering setting is
  `Rendering`, or a category under it, such as `Rendering.Shadows` for the settings of the shadows of each gem.

## The gems

The summary of each gem's `Renderer` tells what it draws. The sources of each gem are in its
`THIRD-PARTY-NOTICES.md`.

- **Lights.** A light gives no light past its range. The intensity of a rect light is in candela, so its luminance
  is its intensity over its area. It gives light from its +Z side, and its shadow is cast from its center.
- **Ambient floor.** No open shadow is pitch black: the indirect diffuse light of a surface is at least its diffuse
  color times the floor. The ambient occlusion darkens the floor, so corners show in a room that no sky lights.
- **Ambiance.** The ambient light and the floor are data of the domain. The `Ambiance` with no `Volume` is the
  world's. Its `Share` makes the floor follow the light of the brightest directional light, so the night stays dark.
  Where an `Ambiance` with a `Volume` holds, its values replace the world's by the weight of the volume.
- **Post effects.** Each effect is a material. It holds in the `Volume` of its entity, or everywhere when the entity
  has none. A pixel effect changes the picture and fades in as the camera goes into the volume. A point effect holds
  at each point inside the volume, so it shows from outside. The kinds are in [Shaders](SHADERS.md#contracts).
- **Roofed rooms.** The sky occlusion map takes a roof as thin, and lets the sky's light in under it. Each roofed
  room thus needs a volume with the point effect `SkyOcclusionEffect`:
  - A face that ends in a wall is at least `BlendDistance` past the inner face of the wall, and in front of its
    outer face.
  - Two boxes that meet overlap by at least `BlendDistance`. Two half weights at one point leave a quarter of the
    sky's light.
  - No face comes out through a roof or a wall. Else the outside loses the sky's light.

### Reflections

A `Reflection` is a reflection probe at the place of its entity. Put it in the middle of a room, or near the
reflective surfaces that need it. A probe gives no diffuse light.

- A surface inside the box of the probe's `Size` takes its specular light. The light fades to none at each face
  over the `Falloff` part of the size. Nothing tests if the probe sees the surface, so let the box end inside the walls of
  the room: a surface past a wall that is inside the box takes the probe's light too.
- A reflection shows the probe's cube on the faces of a box: its `ReflectedSize`, or its `Size` when that is zero.
  Give it the size of the room, so that a smooth surface shows the walls in their place.
- On a rough surface, the reflection moves off that box by the roughness. The cube is filtered from the probe's
  center, so the place on the box makes sharp steps on a rough surface.

## Materials

A material is a material shader and its params ([Shaders](SHADERS.md)). The material asset says how the surface mixes
with what is behind it:

| Phase | Material | How it draws |
| --- | --- | --- |
| Opaque | `transparency` is `opaque` | In the prepass. One full-screen pass then lights each pixel |
| Masked | `transparency` is `masked` | As opaque, with the pixels under `alphaCutoff` cut out |
| Transmissive | The shader is translucent, or `transmission.specular` is more than 0 | After the opaque ones. It refracts a copy of the picture behind it |
| Transparent | `transparency` is `transparent` | After the opaque ones, blended |

- An opaque or masked material casts shadows, and a transmissive or transparent one casts none. `castsShadows` in the
  material asset changes this.
- A model that casts shadows is closed where light must not pass: no hole, and no gap at a seam between two parts. A
  caster that keeps the sun off a surface just behind it is thicker than the sun's biases.
- Only the two nearest glass surfaces of each pixel draw. The others are dropped, and the log tells the count.
- The diffuse transmission lets the light of the sun, the sky and the ambient light through to the back of a
  surface. The point, spot and rect lights do not pass.
- A porous material shader, as `Foliage`, lets the sky's light through it. A renderer with any porous material is
  porous whole. Two limits follow:
  - A model whose bark and leaves are two renderers does not join: its bark stays solid.
  - A solid model with one porous material in the same renderer turns porous whole, so the sky reaches under its
    roof. Give that material its own renderer.

### Vertex occlusion

Core bakes the occlusion of each vertex of a porous mesh, so a leaf deep in a crown is dark. The bake is a port of
[BNAO](https://github.com/Fewes/BNAO) (Felix Westin, MIT).

- The bake takes one mesh at a time, and two frames for each mesh. Until its bake, a mesh draws with no occlusion. A
  gem that bakes something from the vertices of a mesh waits for it.
- Only the mesh's own surfaces hide the sky: a tree's leaves do not darken its trunk, which is another mesh.
- A mesh that two materials draw bakes with the material of its first instance.

## Picture size and style

- `Rendering.Resolution` is the size that the world draws at, in pixels. At `0 0`, it is the size of the picture.
- With `Rendering.Upscaling.Enabled`, the picture has the size `Rendering.Upscaling.To`: at `0 0`, the size of the
  window. The world then draws at the largest size of the picture's shape that fits in `Rendering.Resolution`.
- `Rendering.Upscaling.Filter` is how the picture gets larger. `Temporal` upscales at most 2 times on each axis, and
  the window upscales the rest. With `Nearest`, `TemporalAntiAliasing` does nothing, so the pixels are hard.
- The window shows a picture of another size as large as fits with its shape, in the middle. A screenshot has the
  size of the window.
- The settings of `Rendering.Textures` and `Rendering.Output` change the look of the picture, from hard pixels with
  few colors to a smooth picture with each color. They are a prototype. With a palette, the color bits do nothing.
  A debug view shows its values with no style.

## Failures

What each failure looks like, and how a gem reports one, are in [Debugging](DEBUGGING.md#failures). A failure of a
frame is one line of the banner at the top of the window. A screenshot is taken before the banner, so it shows the
picture alone.

## Debug views

Each gem gives the debug views of its own data with `gem.DebugView`, each as `Gem.Name`.
`query Debug.Views.All` lists them. `set Debug.Views.Shown <key>` shows one in place of the picture, and `Final` shows
the finished frame.

- Each view has a summary, which `query Debug.Views.All` gives. The gem of the debug lines names the view while it
  shows ([DebugTools](DEBUGGING.md#debugtools)).
- A step does work for its own views only while one shows.
- A Data view shows as it is. A Light view goes through the temporal gem and the post effects as the picture does.

To measure the light against a path tracer, use the reference views ([Debugging](DEBUGGING.md#reference-views)).
`screenshot --hdr` saves the window before the exposure and the tonemap, in nits.

## Change the renderer

A gem works only through the render graph, which its step gets with the frame. Core owns each resource of the GPU:
no gem holds a texture, a buffer or a sampler from frame to frame.

- **Publish what a step draws as data.** A `LateUpdate` hook of the `Renderer` publishes it, and the `Renderer` owns
  the hand-off to the render thread. The newest value goes through a `Mailbox<T>`, and what must not be lost goes
  through a `Channel<T>`.
- **Keep the state of a view by its view.** A step that runs one time for each view keeps what it holds for a view by
  the view of its frame.
- **Declare each resource that a pass reads or writes,** also one that its shader reads through an id in its
  constants. The graph runs a pass as early as its declared uses let it, also before a pass of an earlier stage.
- **Wait for the shaders.** A step draws nothing until each shader entry point that it runs is built. It asks the
  graph first, and returns for this frame when they are not ready.
- **Check the asks.** A step makes its asks for resources, then checks one time that none failed before it records
  its passes. The graph reports the failed ask
  ([Report a failure from a gem](DEBUGGING.md#report-a-failure-from-a-gem)).
- **Say how long a resource lives** when you ask for it. A step keeps no record of the frames in which it ran:
  - A texture of this frame keeps nothing from the frame before. Its first use in each frame writes all of it.
  - A previous texture is what the frame before wrote under the same name, or none.
  - A kept resource stays, and tells when it is stale. The step fills it in each frame that gives it as stale.
- **A flush** makes each previous texture none and each kept resource stale: the CLI command `flush`, a
  replaced world, a shader that is built again after its file changed, and a frame that left out the pass that writes
  the resource or a pass that makes what its writer reads.
- **Ask for an asset in each frame that draws with it.** A model, a texture or a material that no frame asked for in
  10 seconds unloads.
- **Do not keep data by the index of a mesh without its version.** After a model unloads, a different mesh can get
  the index.
- A renderer whose model changes draws its model before until the new model is on the GPU, so a swap shows no hole.
- A C# struct that a shader reads is the twin of a Slang struct. Change both together
  ([Shader Standards](SHADER_STANDARDS.md)).
