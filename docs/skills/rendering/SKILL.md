---
name: rendering
description: Finds, fixes and proves faults in what a renderer draws, against a Blender Cycles reference, close up and far, still and in motion, and holds the frame budget. It ports each technique from a shipped, permissively licensed source and measures each pass before and after. Use it on your own, without being asked, each time you change, review, plan, investigate or answer a question about the renderer or a rendering gem, a `.slang` shader or a C# struct that a shader shares, lights, shadows, global illumination, probes, reflections, the sky, the air, fog, clouds, materials, textures, post-processing, tone mapping, exposure, anti-aliasing, denoising, culling, clusters or impostors as they draw, the frame graph or the GPU resources of the renderer, the look or the light of a scene or a sample, the reference tools or the visual tests. Use it each time the user reports a picture that looks wrong, noisy, flat, leaky, smeared, unstable, too dark or too bright, each time a task touches the GPU time, the VRAM or the frame time of rendering (with the profiling skill), and before you say that a picture is right.
---

# Rendering

Use this skill for any work on what Magic draws. The commands, views, files, switches and time limits are in the
Rendering part of [PROJECT.md](../PROJECT.md). How the tools measure is in
[Reference views](../../DEBUGGING.md#reference-views). Each fault, its test and its reject rule are in
[FAULTS.md](FAULTS.md).

Work the way John Carmack would: from first principles, with numbers that you measured, with code that runs, and with
the simplest design that does the job. [How to work](#how-to-work) gives this as rules, and its
[Hard rules](#hard-rules) win over every habit and every guess.

**A fault that you can see is a fail, whatever the rows say.** A leak, a lit seam, a shimmer or a flicker in any
picture fails the branch, also when every row passes: the rows measure only their points, and a fault can be anywhere.
Before you say that a picture is right, look over the whole of Magic's picture in `side.png` of every view and hour of
the run, and its frames in motion, part by part. A fault that you see and that no row measures also gets a row or a
point that measures it, in the same branch.

**Judge contrast, not absolute brightness.** Magic does not have to match the light of Cycles in nits. It must match
the relations in the light: the darks against the brights, a room against its window, a shadow against the lit ground,
a corner against the open wall. The rows divide Magic's light by its median patch ratio first, and `patch ratio
median` prints as information only ([Reference views](../../DEBUGGING.md#reference-views)).

| The work | Start with |
| --- | --- |
| A change to the renderer, a shader, a material or the light of a scene | [First run](#1-first-run), then [The loop](#2-the-loop) |
| A picture that looks wrong | Its fault in [FAULTS.md](FAULTS.md), then the [investigate skill](../investigate/SKILL.md) |
| GPU time, VRAM or frame time | The [profiling skill](../profiling/SKILL.md). The GPU time row has no limit |
| A review, a plan or a question | [The bar](#4-the-bar) and [The rules](#7-the-rules). Name the view, the hour and the file you read |
| A new technique or a new pass | [Hard rules](#hard-rules): find the shipped source first |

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
  build both behind a switch, run them in the same run and compare the numbers and the pictures. Keep the winner and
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

- A guess about performance is often wrong. Measure the GPU time of each pass before and after a change, with the
  same tool, view, hour and configuration ([profiling skill](../profiling/SKILL.md)).
- Design for the worst frame, not for the mean. A frame time that is steady is better than a lower mean with spikes.
  Report the mean, the 99th percentile and the worst frame. A spike is a fault, also when the mean is in budget.
- Count the work that a frame sends to the GPU: draws, dispatches, barriers and the bytes that it uploads. A count
  that grows with the scene where it must not is a fault.

### Hard rules

These rules have no exceptions. Only the user can change one.

1. **No invented techniques.** Each technique is a port of a named, shipped implementation with a permissive licence:
   MIT, BSD, Apache 2.0 or zlib. Never port GPL or LGPL code. Before you write the code, name the source, its file,
   its commit and its licence. Keep the port close to the source: its names, its structure and its constants. Slang
   compiles HLSL nearly as written. Translate WGSL or GLSL function by function. Each gem with ported code has a
   `THIRD-PARTY-NOTICES.md` that names each source, its commit and its licence. A technique with no shipped source
   is the user's decision: ask before you write it.
2. **No result without the Cycles visual tests.** Do not say that a picture is better, right or fixed before
   `tools/Scripts/VisualTests.ps1` ran against the control and you looked at its pictures. A build, a passing test
   or a screenshot alone proves nothing about the light.
3. **A visible fault is a FAIL.** A blob, a light leak, a picture that changes when only the camera turns or moves,
   a flicker, grain, a lit seam or a halo fails the change, whatever the rows say ([The bar](#4-the-bar)).
4. **Hold the frame budget.** In the MountainCabin sample at 1920×1080, a Debug build runs at 200 fps or more
   (5.0 ms each frame), and an Optimize build at 400 fps or more (2.5 ms each frame). The 99th percentile frame of a
   run of its own, after the view settles, must be in budget, not only the mean. A change that takes a frame over
   budget fails, like a fault.
5. **No hacks.** Never hide a fault with a clamp, a constant of light, a shorter ray, more occlusion, a special case
   for a view or a value that only the tests see. Find the stage that makes the fault and fix it there.

## 1. First run

Run these four commands in this order, each with a time limit ([timeouts skill](../timeouts/SKILL.md)):

```powershell
# 1. Before you change code: the control, the merge target's code on this machine, 3 times, from a worktree of its
#    own (The tools). Keep the folder that it prints, Screenshots/Reference/<date>-<time>-<commit>, until the merge
#    target moves.
tools/Scripts/VisualTests.ps1 -View cabin-room -Hour 12 -Tier Quick -Repeat 3 -Configuration Optimize
# 2. After one change, behind a switch: the same run against the control.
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
5. `side.png`, all of Magic's picture beside all of Cycles', and `ratio.png`. Look over every part of both pictures,
   not only the points.

## 2. The loop

```mermaid
flowchart TD
    Control[Control run of the merge target, kept] --> Change[Change one thing, behind a switch]
    Change --> Quick[Quick run of the view and hour, -Against the control]
    Quick --> Look[Look at the crops and the pictures]
    Look -- WORSE or a fault --> Change
    Look --> Full[Full run of every view and hour]
    Full --> Blind[The blind review]
    Blind --> User[The user's review: pictures and table]
```

| Step | Time, measured on this machine |
| --- | --- |
| The build | About 30 s, 85 s after a change to a shared project |
| A Quick run of one view and hour | About 2 minutes: 50-60 s of Magic, the rest is the comparison |
| A Quick run of 4 views at one hour | About 3.5 minutes: one load of Magic takes every view of an hour |
| A control of 3 runs of 2 views at one hour | About 5 minutes |
| The still rows of one view and hour again, from its still frames, with no Magic | About 40 s (`tools/Reference/Compare.py`) |

## 3. The order of priority

When two rules pull two ways, the rule higher in this list wins.

1. **A light leak fails the picture**, at any hour, close up and far, still and in motion. Never hide a leak with
   ambient occlusion, a clamp or a shorter ray. Find the ray or the probe that carries the light through the wall
   ([Light leak](FAULTS.md#light-leak)). Judge the sealed room against Cycles, which holds a mean of 0.00001 nits
   there, not against the control or the old code. Report its mean, its 99th percentile and its worst point. A
   change that moves them away from Cycles is WORSE, also under the 0.05 limit.
2. **A fault that the eye sees fails the picture**, whatever the numbers say.
3. **A row that fails fails the picture**, whatever the picture looks like.
4. **A frame over budget fails the change** ([Hard rules](#hard-rules), rule 4). A fix that costs frame time is
   not done until the frame is in budget again, or the user accepts the cost.
5. **No row gets WORSE than the control.** A fix makes the rows that it aims at BETTER and leaves each other row SAME
   or BETTER. A row is WORSE when it moves away from its limit by more than the larger of its tolerance and the
   control's spread.
6. **Rank two versions by their visible faults first, then by their relative contrast, then by their frame time.**
   A version with fewer faults that you can see wins. Between two versions with the same faults, the one whose
   relative rows and `contrast` row are nearer to Cycles wins. Between two versions that are equal in both, the
   faster one wins. A version that is closer to the brightness of Cycles is never a reason to accept a fault.
7. **The look of the picture is the user's decision**
   ([Decisions that are the user's](#10-decisions-that-are-the-users)).
8. Where this skill is stricter than [PROJECT.md](../PROJECT.md) or another skill, follow this skill.

## 4. The bar

The aim is the lighting quality of UE5 Lumen and Nanite. A picture passes only when all of these are true:

- No light leak.
- Each row of the visual tests passes, and no row is WORSE than the control.
- The picture looks like the preview of its view and hour: the shape and the place of each sun patch, each shadow and
  each highlight, and the contrast between them. Its brightness as a whole can differ.
- It has no blob, dot, line, band, halo, grain or flicker, close up and at a distance.
- It stays the same while the camera turns and moves, and settles after a move with no trail. Only the exposure
  can adapt.
- Its frame time is in budget in Debug and in Optimize, at the 99th percentile ([Hard rules](#hard-rules)).
- Each technique in it names its shipped source and licence.

Never write "fixed", "gone" or "matches" before the user saw the pictures. Write what you measured and what you saw.

## 5. Agent rules

- **Never change the measure in a fix.** Do not edit a limit, a tolerance, a reference, a view's point or the code
  that measures, in the same change as a fix. A change to the tools is a slice of its own.
- **Each claim names a file of a run folder**, a row or a picture. Open a picture before you say anything about it.
- **Look at a stage only through a debug view, and only through the CLI.** Pick a view and read it with the
  commands in [PROJECT.md](../PROJECT.md), Debug views and switches, in `Run.ps1 -Commands`, a script or the
  console. Do not edit a shader, a pass or a gem to show a value for a time, and do not write a value into the
  picture in place of the light.
- **A missing debug view is a slice of its own.** Add it as a view of the gem that owns the data, with a name, a
  summary and a line in [Rendering](../../RENDERING.md). Commit it before the fix that uses it: it is a change to the
  tools ("Never change the measure in a fix").
- **Keep a switch for each stage that a fix changes**, so that a comparison of before and after is a `set`, not a
  rebuild. The switches are in [PROJECT.md](../PROJECT.md), Debug views and switches.
- **Validate the run that you show.** Add `-Validate`: the run then has Vulkan validation and sync validation on, and
  it stops when Magic does not validate. Each validation error is a count in the log row.
- **Get the blind review** before the user sees the work ([The blind review](#the-blind-review)).

## 6. The reference

The reference is a render of the same scene in Blender Cycles. The Blender script builds the scene from the files
that Magic loads. Before you blame the renderer, check the reference: the same scene, the same inputs (sun, sky,
lamps, materials) and real values. A difference that the Cycles scene leaves out is the tool's gap, and the gaps are
in [Reference views](../../DEBUGGING.md#reference-views). Read every number before the exposure. The rows read
Magic's light relative to its median patch ratio, and the leak rows read it in nits.

**The look.** The scene leans to stylized realism. The sky fill, the fire and the lantern are stronger than the real
thing. Their values are in the look table of [PROJECT.md](../PROJECT.md), in the scene's data, which Magic and the
Blender script both read. Never put a look value in the Blender script, in the comparison alone or in a fill that
only Magic adds. The sun, the moon and the albedo of the materials keep real values
([Too dark or too bright outside](FAULTS.md#too-dark-or-too-bright-outside)).

**One term at a time.** A reference with Cycles' passes (`UpdateReferences.ps1 -Passes`) also gets rows of Magic's
albedo, normals and indirect diffuse light, each alone, so a right total cannot hide two wrong terms. Cycles counts
the sky as direct light, so a surface that sees the sky holds more indirect light in Magic.

## 7. The rules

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
  ([Supported Commands and Options](../../CLI.md#supported-commands-and-options)).
- **Run the control from a worktree of its own.** Magic compiles each shader from `src/` when a run first asks for
  it, not from the build. A shader that you edit while a control runs in your worktree goes into the control. One
  control ran all its 54 views with the indirect light left out in this way. Make a detached worktree at the merge
  target's commit, build it, and run the control there.
- **Measure in Optimize.** The waits count frames, and a Debug build runs at about a third of the frame rate. Give
  the control and the change the same `-Configuration Optimize`. Validate in a run of its own (`-Validate`).
- **The run of a change is the next control.** Run a change that you commit with `-Repeat 3`. The next change on
  the same branch uses that folder as its control.
- **Iterate at one hour, then run every hour once.** Run the hours that the change can alter at the end of the
  change, before you show it.
- **Read the GPU time in a run of its own.** Runs share the GPU while `MAGIC_RUN_SLOTS` is more than 1, so the GPU
  time row of a run beside another run is not its own.

## 8. Verification loop

Do these for each change to rendering code, shaders included.

1. **Read the [Engine invariants](../PROJECT.md#engine-invariants).** A change to one row is the user's decision.
2. **Build, then read the log of a run that reaches each entry point that you changed.** A shader compiles when the
   first run asks for it. A failed compile logs `The passes that run <entry point> are left out: <the compiler's text>`,
   and those passes do not run. A build that passes proves no shader compiles.
3. **Validate.** A run with `-Validate`, or with `Debug.IsSyncValidationOn=true`, must log `validating with sync
   validation` on its `GPU:` line. Fix each `VUID-` or `SYNC-HAZARD-` error at its cause before you trust a picture.
   A barrier comes from what a pass declares that it reads and writes, so the cause is usually a wrong declaration
   ([Validation error or sync hazard](FAULTS.md#a-validation-error-or-sync-hazard)).
4. **Look at the stage alone** with its debug view, `set DebugViews.Shown <Owner>.<Name>`
   ([Agent rules](#5-agent-rules)), and read the light before the exposure with `screenshot --hdr` and `Probe.py`.
5. **Capture, when the cause is inside a pass** and steps 3 and 4 name no cause: `Capture.ps1`, then
   `ReadCapture.ps1`. Follow the recipe for the fault in [RenderDoc capture](../../DEBUGGING.md#renderdoc-capture).
6. **Run the visual tests against the control**, and read [FAULTS.md](FAULTS.md) again.

## 9. Find, fix and check

Follow the [investigate skill](../investigate/SKILL.md), with two stricter rules:

- Do not fix from the code alone. Each cause comes from a run that turned off one stage at a time and saw the fault go.
- Measure each stage alone against the reference where you can: the term rows and `terms/` crops do this for the
  albedo, the normals and the indirect diffuse light.

Write the cause in one sentence, with its file and line, before you change code. Then:
- Fix the stage that makes the fault. Do not hide it in a later stage.
- Use a proven technique or library, ported from its shipped source ([Hard rules](#hard-rules)). A new dependency
  needs the user's yes.
- One fix changes one thing. Commit it alone.
- After each fix, run the Quick tier against the control for each view and hour that the fix can change. Before you
  show the work, run the Full tier for every view and hour, and get the blind review.

### The blind review

The agent that made a change looks for proof that its fix worked. So a reviewer that did not make the change judges
the pictures. It gets the crops of the run and a list of faults, and not the code, the diff or your claims.

1. Collect the crops of each view and hour, with their captions, from `pictures` in each `metrics.json`.
2. Start a subagent in a fresh context. Give it the prompt below, the crops and the preview of each reference, and
   nothing else.
3. For each crop that names a fault, fix its cause, or give it to the user as an open fault. Do not argue with an
   answer: a crop that you think is right goes to the user with the answer.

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

## 10. Decisions that are the user's

Do not choose these for the user: a value that changes how the picture looks, a tonemap, an exposure behaviour, a
colour grade, a pass limit, a tolerance and a new dependency. Ask with two to four choices, the recommended one first,
each with a picture and its measured cost.

## 11. Report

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
8. What you did not check. Name each fault that the eye sees as a FAIL (rule 2), never as "open" or "a next step".
