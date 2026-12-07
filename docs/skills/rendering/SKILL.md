# Rendering

The views, files, commands, debug views and stage settings are in [VALUES.md](VALUES.md). Each fault, its test and its
reject rule are in [FAULTS.md](FAULTS.md). How the tools measure is in
[Reference views](../../DEBUGGING.md#reference-views).

| The work | Start with |
| --- | --- |
| A change to the renderer, a shader, a material or the light of a scene | [The loop](#the-loop), then [The finish pass](#the-finish-pass) |
| A picture that looks wrong | Its fault in [FAULTS.md](FAULTS.md), then the [investigate skill](../investigate/SKILL.md) |
| GPU time, VRAM or frame time | The [profiling skill](../profiling/SKILL.md). The GPU time row has no limit |
| A review, a plan or a question | [The ranked rules](#the-ranked-rules) and [Rules from past faults](#rules-from-past-faults). Name the view, the hour and the file you read |
| A new technique or a new pass | "Ported techniques only": find the shipped source first |

## The ranked rules

A picture passes only when it breaks none of these rules. When two rules pull two ways, the higher rule wins. A rule
marked **hard** has no exception at any place in the list: only the user can change it. Where this skill is stricter
than [PROJECT.md](../PROJECT.md) or another skill, follow this skill. The aim is the lighting quality of UE5 Lumen
and Nanite.

1. **No light leak** (hard). A light leak fails the picture at any hour, close up and far, still and in motion. Find
   the ray or the probe that carries the light through the wall ([Light leak](FAULTS.md#light-leak)). Judge the
   sealed room against Cycles, which holds a mean of 0.00001 nits there, not against the control or the old code.
   Report its mean, its 99th percentile and its worst point. A change that moves them away from Cycles is WORSE,
   also under the 0.05 limit.
2. **No visible fault** (hard). A fault that you can see fails the picture and the branch, close up and at a distance,
   also when every row passes: a lit seam, a shimmer, a flicker, a blob, a dot, a line, a band, grain, a halo, a trail
   after a move, or a picture that changes while only the camera turns or moves. Only the exposure can adapt. The rows
   measure only their points, and a fault can be anywhere. Look over every part of both pictures in `side.png` of every
   view and hour of the run, and Magic's frames in motion, part by part. A fault that you see and that no row measures
   gets a row or a point that measures it, in the same branch. In the report, name it a FAIL, never "open" or "a next
   step".
3. **Each row passes.** A row of the visual tests that fails fails the picture, whatever the picture looks like.
4. **Hold the frame budget** (hard). In the MountainCabin sample at 1920×1080, a Debug build runs at 200 fps or more
   (5.0 ms each frame), and an Optimize build at 400 fps or more (2.5 ms each frame). The 99th percentile frame of a
   run of its own, after the view settles, must be in budget, not only the mean. A change over budget fails. A fix
   that costs frame time is not done until the frame is in budget again, or the user accepts the cost.
5. **No row WORSE than the control.** A fix makes the rows that it aims at BETTER and leaves each other row SAME or
   BETTER. A row is WORSE when it moves away from its limit by more than the larger of its tolerance and the
   control's spread.
6. **Ported techniques only** (hard). Each technique is a port of a named, shipped implementation with a permissive
   licence: MIT, BSD, Apache 2.0 or zlib. Never port GPL or LGPL code. Before you write the code, name the source,
   its file, its commit and its licence. Keep the port close to the source: its names, its structure and its
   constants. Slang compiles HLSL nearly as written. Translate WGSL or GLSL function by function. Each gem with
   ported code has a `THIRD-PARTY-NOTICES.md` that names each source, its commit and its licence. Such a port is
   allowed: the rule of PROJECT.md against external code forbids a copied library, not a port with its licence. A
   technique with no shipped source is the user's decision: ask before you write it.
7. **No hacks** (hard). Never hide a fault with a clamp, a constant of light, a shorter ray, more occlusion, a
   special case for a view or a value that only the tests see. Fix the stage that makes the fault, not a later
   stage.
8. **Proof before a claim** (hard). Do not say that a picture is better, right or fixed before
   `tools/Scripts/VisualTests.ps1` ran against the control and you looked at its pictures. A build, a passing test
   or a screenshot alone proves nothing about the light. Never write "fixed", "gone" or "matches" before the user saw
   the pictures. Write what you measured and what you saw.
9. **Judge contrast, not brightness.** Magic does not have to match the light of Cycles in nits. It must match the
   relations in the light: the darks against the brights, a room against its window, a shadow against the lit
   ground, a corner against the open wall. The picture must look like the preview of its view and hour: the shape
   and the place of each sun patch, each shadow and each highlight, and the contrast between them. Its brightness as
   a whole can differ. The rows divide Magic's light by its median patch ratio, and `patch ratio median` prints as
   information only. The leak rows read nits. Read every number before the exposure.
10. **Rank two versions** by their visible faults first, then by their relative contrast, then by their frame time.
    The version with fewer faults that you can see wins. With the same faults, the one whose relative rows and
    `contrast` row are nearer to Cycles wins. With both equal, the faster one wins. To be closer to the brightness of
    Cycles is never a reason to accept a fault.
11. **The look is the user's decision** ([Decisions that are the user's](#decisions-that-are-the-users)).

## How to work

### Start from first principles

- Start from what the GPU and the math permit, not from what other engines usually do. Before you write a pass, write
  down what it reads, what it writes, the bytes that it moves each frame and its work for each pixel. Then estimate
  its cost at 1920×1080, and compare the estimate with the measured cost after you build it.
- Know each light term as math: the integral that it approximates, its units and what it leaves out. Read the
  derivation in the source, or derive it. Do not copy a constant that you cannot explain.
- Know the whole stack under a pixel: the C# that records the pass, the barriers, the Slang source, the SPIR-V that
  the compiler makes, and the GPU that runs it. When a number is wrong, follow it down the stack until you find the
  layer that makes it.

### Let the code decide

- A working implementation and a measured run decide between two ideas. When two proven techniques can do one job,
  build both, run each against the same control and compare the numbers and the pictures. Keep the winner and
  delete the other.
- Get a working version first, then measure it, then refine it. Make small steps, and run and look at each one.
- Read the source: the shipped implementation that you port, the full validation message, the compiler's output and
  the code of the layer below yours. A library or a driver is not a black box.

### Keep it simple

- A complex fix means that you do not know the cause yet. Find the cause, then make the small fix.
- Prefer fewer passes, fewer resources, fewer state changes and fewer branches. Remove a pass before you optimise it.
- Feed the GPU in large, regular batches: few draws, few dispatches, few barriers and no read back to the CPU in a
  frame.
- Delete the code that a change makes dead, in the same change.

### Measure, then believe

- A guess about performance is often wrong. Measure the GPU time of each pass before and after a change, in
  Optimize, with the same tool, view and hour ([profiling skill](../profiling/SKILL.md)).
- Design for the worst frame, not for the mean. A frame time that is steady is better than a lower mean with spikes.
  Report the mean, the 99th percentile and the worst frame. A spike is a fault, also when the mean is in budget.
- Count the work that a frame sends to the GPU: draws, dispatches, barriers and the bytes that it uploads. A count
  that grows with the scene where it must not is a fault.

## First run

[The finish pass](#the-finish-pass), and a slice that looks for the cause of a picture fault, run these four
commands in this order, each with a time limit ([timeouts skill](../timeouts/SKILL.md)):

```powershell
# 1. The control: the merge target's code on this machine, 3 times, from a worktree of its
#    own (The tools). Keep the folder that it prints, Screenshots/Reference/<date>-<time>-<commit>, until the merge
#    target moves.
tools/Scripts/VisualTests.ps1 -View cabin-room -Hour 12 -Tier Quick -Repeat 3 -Configuration Optimize
# 2. After one change: the same run against the control.
tools/Scripts/VisualTests.ps1 -View cabin-room -Hour 12 -Tier Quick -Repeat 3 -Configuration Optimize -Against <the control's folder>
# 3. The view in Magic itself.
tools/Scripts/Run.ps1 -Commands 'wait loaded', 'view cabin-room', 'wait 120', 'screenshot', 'wait 5s', 'exit'
# 4. The light at a point of a picture, in nits, with Blender's own python.exe.
& "<Blender>/<version>/python/bin/python.exe" tools/Reference/Probe.py <picture> --point carpet --view cabin-room --hour 12
```

Read these files of each view and hour of a run, in this order:

1. `report.html` of the run: the rows that fail, and the rows that are WORSE than the control.
2. `suspects/`: the 10 patches where Magic and Cycles differ most, each at its own exposure.
3. `terms/albedo/` and `terms/indirect/`: the same for one term alone. A leak shows in `terms/indirect/`.
4. `flicker/` and `grain/`: the patches that move between frames or hold grain, at twice the size.
5. `side.png`, all of Magic's picture beside all of Cycles', and `ratio.png` ("No visible fault").

## The loop

A slice of rendering work gets only the fast check: the [Verification loop](#verification-loop). The visual tests,
the control and the blind review run one time, in [The finish pass](#the-finish-pass), when the user says "finish".

1. Find the cause with the [investigate skill](../investigate/SKILL.md), and with two stricter rules:
   - Do not fix from the code alone. Each cause comes from a run that turned off one stage at a time and saw the
     fault go.
   - Measure each stage alone against the reference where you can: the term rows and the `terms/` crops do this for
     the albedo, the normals and the indirect diffuse light.

   A slice whose goal is to find the cause of a picture fault can run the Quick tier of one view and hour, as in
   [First run](#first-run). That measurement is the work of the slice. Other slices run no visual tests.
2. Change one thing ("Ported techniques only", "No hacks"). One fix changes one thing. Commit it alone.
3. Do the [Verification loop](#verification-loop), and start the next slice.

## The finish pass

The [finish skill](../finish/SKILL.md) starts it when `tools/Scripts/AgentTaskComplete.ps1` validates the branch at
the `Visual` level: the branch changed a shader or rendering code.

1. Run the control from a worktree of the merge target's code ([First run](#first-run)).
2. Run the Quick tier against the control for each view and hour that the branch can change, and look at the crops
   and the pictures. If a row is WORSE or you see a fault, fix its cause in a slice, and run again.
3. Run the Full tier for every view and hour, and get [the blind review](#the-blind-review).
4. Give the [Report](#report), with the pictures and the table, for the user's review.

| Step | Time, measured on this machine |
| --- | --- |
| The build | About 30 s, 85 s after a change to a shared project |
| A Quick run of one view and hour | About 2 minutes: 50-60 s of Magic, the rest is the comparison |
| A Quick run of 4 views at one hour | About 3.5 minutes: one load of Magic takes every view of an hour |
| A control of 3 runs of 2 views at one hour | About 5 minutes |
| The still rows of one view and hour again, from its still frames, with no Magic | About 40 s (`tools/Reference/Compare.py`) |

## Verification loop

Do these for each slice that changes rendering code, shaders included. It is the fast check of the slice.

1. **Read the [Engine invariants](VALUES.md#engine-invariants).** A change to one row is a sweeping change and the
   user's decision.
2. **Build, then read the log of a run that reaches each entry point that you changed.** A shader compiles when the
   first run asks for it. A failed compile logs `The passes that run <entry point> are left out: <the compiler's text>`,
   and those passes do not run. A build that passes proves no shader compiles.
3. **Validate.** A run with `-Validate`, or with `Debug.IsSyncValidationOn=true`, must log `validating with sync
   validation` on its `GPU:` line. Fix each `VUID-` or `SYNC-HAZARD-` error at its cause before you trust a picture.
   A barrier comes from what a pass declares that it reads and writes, so the cause is usually a wrong declaration
   ([Validation error or sync hazard](FAULTS.md#a-validation-error-or-sync-hazard)).
4. **Look at the stage alone** with its debug view, `set DebugViews.Shown <Owner>.<Name>`
   ([Agent rules](#agent-rules)), and read the light before the exposure with `screenshot --hdr` and
   `tools/Reference/Probe.py`.
5. **Capture, when the cause is inside a pass** and neither the validation nor the debug view names a cause:
   `tools/Scripts/Capture.ps1`, then `tools/Scripts/ReadCapture.ps1`. Follow the recipe for the fault in
   [RenderDoc capture](../../DEBUGGING.md#renderdoc-capture).

The visual tests against the control run in [The finish pass](#the-finish-pass), not here.

## Agent rules

- **Never change the measure in a fix.** Do not edit a limit, a tolerance, a reference, a view's point or the code
  that measures, in the same change as a fix. A change to the tools is a slice of its own.
- **Each claim names a file of a run folder**, a row or a picture. Open a picture before you say anything about it.
- **Look at a stage only through a debug view, and only through the CLI.** Pick a view of
  [Debug views and stage settings](VALUES.md#debug-views-and-stage-settings) and read it with `set` and `query`, in
  `tools/Scripts/Run.ps1 -Commands`, a script or the console. Do not edit a shader, a pass or a gem to show a value
  for a time, and do not write a value into the picture in place of the light.
- **A missing debug view is a slice of its own.** Add it as a view of the gem that owns the data, with a name, a
  summary and a line in [Rendering](../../RENDERING.md). Commit it before the fix that uses it: it is a change to the
  tools.
- **Validate the run that you show.** Add `-Validate`: the run then has Vulkan validation and sync validation on, and
  it stops when Magic does not validate. Each validation error is a count in the log row.

## The reference

Before you blame the renderer, check the reference: the same scene, the same inputs (sun, sky, lamps, materials) and
real values. A difference that the Cycles scene leaves out is the tool's gap, and the gaps are in
[Reference views](../../DEBUGGING.md#reference-views).

### The look

The scene leans to stylized realism. The sky fill, the fire and the lantern are stronger than the real thing. Their
values are in [The look](VALUES.md#the-look) of the values, in the scene's data, which Magic and the Blender script
both read. Never put a look value in the Blender script, in the comparison alone or in a fill that only Magic adds.
The sun, the moon and the albedo of the materials keep real values
([Too dark or too bright outside](FAULTS.md#too-dark-or-too-bright-outside)).

### One term at a time

A reference with Cycles' passes (`tools/Scripts/UpdateReferences.ps1 -Passes`) also gets rows of Magic's albedo,
normals and indirect diffuse light, each alone, so a right total cannot hide two wrong terms. Cycles counts the sky
as direct light, so a surface that sees the sky holds more indirect light in Magic.

## Rules from past faults

Each rule comes from a fault that this project made, and names it. A rule holds while its fault can come back.

### Light

- Never bend a curve or a clamp in absolute units. The light in this scene runs from 0.1 to 100,000 nits
  ([Too dark or too bright inside](FAULTS.md#too-dark-or-too-bright-inside)).
- A filter must not change the mean. Measure the mean before and after it
  ([Grain, blotches and fireflies](FAULTS.md#grain-blotches-and-fireflies)).
- A ray that reaches nothing within its range takes the sky, not the probes. A ray that lands on a back face is
  blocked ([Light leak](FAULTS.md#light-leak)).
- Light and shadow must not read only the screen. Ambient occlusion from the screen is allowed on the indirect light
  alone, within about 1 m, with a fade at the screen's edges
  ([Light that ignores what is off screen](FAULTS.md#light-that-ignores-what-is-off-screen)). A contact shadow is
  the other exception: a march of at most a few tens of centimetres through the depth buffer towards the light, which
  only multiplies a shadow map's result and fades at the screen's edges.

### Time

- A history needs a count of its frames. A pixel with a short history needs a wide blur, not a long blend
  ([Noise at the screen's edges](FAULTS.md#noise-at-the-screens-edges)).
- A history needs a clamp that keeps the mean, and a fast path that follows a change within a few frames
  ([Light that holds after a change](FAULTS.md#light-that-holds-after-a-change)).
- Read the history where the surface was, by its velocity and the jitter's move. Feed it from the blend before any
  filter ([Streaks and dashes in motion](FAULTS.md#streaks-and-dashes-in-motion)).
- Count a history texel as the same surface by its depth and its normal
  ([Smearing and ghosting](FAULTS.md#smearing-and-ghosting)).

### Shadows and reflections

- Blur a shadow by the width of its soft edge at that pixel, never by a fixed number of pixels. A shadow is sharp
  where it meets its caster ([Soft or lit contact](FAULTS.md#soft-or-lit-contact)).
- Start a shadow ray on its own face ([Shadow acne and peter-panning](FAULTS.md#shadow-acne-and-peter-panning)).
- Trace only a surface smooth enough for a traced reflection, and do not raise the indirect specular towards edge-on
  where nothing traces it ([Reflections that look off](FAULTS.md#reflections-that-look-off)).

### The tools

These keep a measurement honest ([Measurement faults](FAULTS.md#measurement-faults)).

- Take the "before" numbers with the same tool, view and hour: the control.
- A row moves between two runs of the same code. Over 3 runs, the three-angle row of a point moves by up to 0.085 and
  the fireflies by up to 13 %, whatever the waits. Read a change against the control's spread, not against one run.
- Never cut the reference's diffuse bounces or turn its caustics off: each takes about 16 % of the room's light away.
  Never use Fast GI for the reference: it takes 55.5 % away.
- **What Magic knows is asked from Magic through a command.** A tool holds no copy of an engine rule
  ([The engine's own commands](VALUES.md#the-engines-own-commands)).
- **Run the control from a worktree of its own.** Magic compiles each shader from `src/` when a run first asks for
  it, not from the build. A shader that you edit while a control runs in your worktree goes into the control. One
  control ran all its 54 views with the indirect light left out in this way. Start a subagent with
  `isolation: "worktree"`. It runs `git checkout --detach <merge target>`, builds, and runs the control there.
- **Measure in Optimize, never in Debug.** The waits count frames, and a Debug build runs at about a third of the
  frame rate. Give the control and the change the same `-Configuration Optimize`. Validate in a run of its own
  (`-Validate`). The one number from a Debug build is its frame time, for "Hold the frame budget" and the report.
- **The last run is the next control.** Run the Quick tier of the finish pass with `-Repeat 3`. A fix in the same
  finish pass uses that folder as its control.
- **Iterate at one hour, then run every hour once.** Run the hours that the change can alter at the end of the
  change, before you show it.
- **Read the GPU time in a run of its own.** Runs share the GPU while `MAGIC_RUN_SLOTS` is more than 1, so the GPU
  time row of a run beside another run is not its own.

## The blind review

A reviewer that did not make the change judges the pictures, before the user sees the work. It gets the crops of the
run and a list of faults, and not the code, the diff or your claims.

1. Collect the crops of each view and hour, with their captions, from `pictures` in each `metrics.json`.
2. Start a subagent in a fresh context. Give it the prompt below, the crops and the preview of each reference, and
   nothing else.
3. For each crop that names a fault, fix its cause, or give it to the user as a fault that fails the picture. Do not
   argue with an answer: a crop that you think is right goes to the user with the answer.

```text
You review pictures of a game renderer against a path-traced reference. Open each crop file below and look at it at
full size. In each crop, Magic is on the left and the reference is on the right, unless its caption says other.
A yellow box marks the patch to judge. For each crop, give one line: the file, then each fault of this list that
you see in the box, or "none":
- light where the reference is dark
- a bright line at a seam or a corner
- a flat shade where the reference has a shape or a gradient
- a wrong colour
- grain or dots
- a part that changes between the first and the last frame
- a shadow that does not fit the object that casts it
Then give one line for each fault that you see outside the boxes. Do not guess a cause. Judge only what the
pictures show.
<the crop files, each with its caption>
<the preview of each reference>
```

## Decisions that are the user's

Do not choose these for the user: a value that changes how the picture looks, a tonemap, an exposure behaviour, a
colour grade, a pass limit, a tolerance and a new dependency. Ask with two to four choices, the recommended one first,
each with a picture and its measured cost.

## Report

Give the user:

1. The fault and the cause, with its file and line, and the run that proved it.
2. What changed, by commit.
3. The run folder of a visual tests run on the state that you report, and its table against the control, before and
   after. A report on a change to what is drawn without a run folder is not a report: hand-made screenshots do not
   replace it.
4. The answers of the blind review, and what you did about each fault that it named.
5. The pictures: the side-by-side picture, still and in motion, at full size.
6. The frame time in Debug and in Optimize at 1920×1080: the mean, the 99th percentile and the worst frame, against
   the budget. The GPU time of each pass that the change touched, before and after.
7. The source of each technique that the change ports: its name, file, commit and licence.
8. What you did not check. Name each fault that the eye sees as a FAIL ("No visible fault").
