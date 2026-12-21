# Rendering

This skill holds the rules. Each name, command, view, limit and value of the project is in
[Rendering](../PROJECT.md#rendering) of PROJECT.md. [FAULTS.md](FAULTS.md) gives each fault and its reject rule.

| The work | Start with |
| --- | --- |
| A change to the renderer, a shader, a material or the light of a scene | [The loop](#the-loop) |
| A picture that looks wrong | Its fault in [FAULTS.md](FAULTS.md), then the [investigate skill](../investigate/SKILL.md) |
| GPU time, VRAM or frame time | The [profiling skill](../profiling/SKILL.md) |
| A review, a plan or a question | [The ranked rules](#the-ranked-rules) and [Rules from past faults](#rules-from-past-faults). Name the view, the hour and the file that you read |
| A new technique or a new pass | "Ported techniques only": find the shipped source first |

## The ranked rules

A picture passes only when it breaks none of these rules. When two rules pull two ways, the higher rule wins. Only
the user can change a rule marked **hard**. Where this skill is stricter than [PROJECT.md](../PROJECT.md) or another
skill, follow this skill. The aim of the project is in [Aim and frame budget](../PROJECT.md#aim-and-frame-budget).

1. **No light leak** (hard). Light through a wall, a roof, a floor or a seam fails the picture at any hour, close up
   and far, still and in motion. Each leak row of the visual tests must stay under its limit. Read their values. A
   change that raises one is worse, also under the limit, where the verdict says SAME.
2. **No visible fault** (hard). A fault that you can see fails the picture and the branch, close up and far, also
   when each row passes: a lit seam, a shimmer, a flicker, a blob, a dot, a line, a band, grain, a halo, a trail
   after a move, or a picture that changes while only the camera turns or moves. Only the exposure can adapt. The
   rows measure only their points, so look over each part of each picture. A fault that no row measures gets a row
   or a point that measures it, in the same branch. In the report, name it a FAIL, never "open" or "a next step".
3. **Each row passes.** A row of the visual tests that fails fails the picture, whatever the picture looks like.
4. **Hold the frame budget** (hard). The budget judges the 99th percentile frame of each view, not the mean. A
   change over budget fails. A fix that costs frame time is not done until the frame is in budget again, or the user
   accepts the cost.
5. **No row WORSE than the control.** A fix makes the rows that it aims at BETTER and leaves each other row SAME or
   BETTER. The path-traced references are the only reference of the picture (hard). Never judge a picture by its
   difference from a capture of the merge target: a change of the picture is often on purpose. The control only
   measures how far each row of the merge target is from its reference, and the frame time to compare.
6. **Ported techniques only** (hard). Each technique is a port of a named, shipped implementation with a permissive
   licence: MIT, BSD, Apache 2.0 or zlib. Never port GPL or LGPL code. Before you write the code, name the source,
   its file, its commit and its licence ([cite-sources skill](../cite-sources/SKILL.md)). Keep the port close to the
   source: its names, its structure and its constants. A technique with no shipped source is the user's decision:
   ask before you write it.
7. **No hacks** (hard). Never hide a fault with a clamp, a constant of light, a shorter ray, more occlusion, a
   special case for a view or a value that only the tests see. Fix the stage that makes the fault, not a later
   stage.
8. **Proof before a claim** (hard). Do not say that a picture is better, right or fixed before the visual tests
   ran against the control and you looked at their pictures. A build, a passing test or a screenshot alone proves
   nothing about the light. Never write "fixed", "gone" or "matches" before the user saw the pictures. Write what
   you measured and what you saw.
9. **Judge contrast, not brightness.** The picture does not have to match the light of the reference in nits. It
   must match the relations in the light: the darks against the brights, a room against its window, a shadow against
   the lit ground. The picture must look like the preview of its view and hour: the shape and the place of each sun
   patch, each shadow and each highlight. A row of the brightness alone is information only. The leak rows read
   nits.
10. **Rank two versions** by their visible faults first, then by their relative contrast, then by their frame time.
    To be closer to the brightness of the reference is never a reason to accept a fault.
11. **The look is the user's decision** ([Decisions that are the user's](#decisions-that-are-the-users)).

## The loop

A slice of rendering work gets only the fast check: the [Verification loop](#verification-loop). It runs no visual
tests, also when it looks for the cause of a picture fault ([The visual tests](#the-visual-tests)).

1. Find the cause with the [investigate skill](../investigate/SKILL.md). Do not fix from the code alone. A cause
   comes from a run that turned off one stage at a time and saw the fault go
   ([Debug views and stage settings](../PROJECT.md#debug-views-and-stage-settings)). A complex fix means that you do
   not know the cause yet.
2. Change one thing ("Ported techniques only", "No hacks"). Delete the code that the change makes dead. Commit the
   change alone.
3. Do the [Verification loop](#verification-loop), and start the next slice.

## Verification loop

Do these for each slice that changes rendering code, shaders included. It is the fast check of the slice. The
command and the log text of each step are in [Verification runs](../PROJECT.md#verification-runs).

1. **Read the [Engine invariants](../PROJECT.md#engine-invariants).** A change to one row is the user's decision.
2. **Build, then read the log of a run that reaches each entry point that you changed.** A build that passes does
   not prove that a shader compiles, when the shader compiles at run time.
3. **Validate in a run of its own**, with the validation of the GPU API on. Fix each validation error and each
   sync hazard at its cause before you trust a picture. The cause is usually a wrong declaration of what a pass
   reads and writes.
4. **Look at the stage alone** with its debug view ([Agent rules](#agent-rules)). Read the light before the
   exposure.
5. **Capture a frame, when the cause is inside a pass** and neither the validation nor the debug view names a cause.

## Agent rules

- **Never change the measure in a fix.** Do not edit a limit, a tolerance, a reference, a view's point or the code
  that measures, in the same change as a fix. A change to the tools is a slice of its own.
- **Each claim names a file of a run folder**, a row or a picture. Open a picture before you say anything about it.
- **Look at a stage only through a debug view, and only through the commands of the app.** Do not edit a shader, a
  pass or a module to show a value for a time, and do not write a value into the picture in place of the light.
- **A missing debug view is a slice of its own.** Add it to the part that owns the data, with a name and a summary.
  Commit it before the fix that uses it.

## The visual tests

Run the visual tests only when the user asks for them in the chat. No skill, script or validation level starts them,
and the [finish skill](../finish/SKILL.md) does not run them. You can propose them in one line when a change can
alter the picture where the screenshots of the validation do not show it. When the user asks for a part, such as one
view, run only that part. The commands, the files of a run and the usual times are in
[The visual tests](../PROJECT.md#the-visual-tests) of PROJECT.md. Give each command a time limit
([timeouts skill](../timeouts/SKILL.md)).

1. Run the control: the code of the merge target, three times, from a worktree of its own. Start a subagent with
   `isolation: "worktree"`. It checks out the merge target detached, builds, and runs the control there. A shader
   that you edit while a control runs in your worktree goes into the control. Keep the control's folder until the
   merge target moves.
2. Run the change against the control, one time, for each view and hour that the branch can change. Iterate at one
   hour.
3. Read the report of the run first: the rows that fail, and the rows that are WORSE than the control. Then read
   the crops of each view and hour. Then look over each part of the side-by-side picture and the ratio map ("No
   visible fault").
4. If a row is WORSE or you see a fault, fix its cause in a slice, and run again.
5. At the end, run the full tier for every view and hour, against a control of the full tier. Then get
   [the blind review](#the-blind-review).
6. Give the [Report](#report), with the pictures and the table, for the user's review.

These rules keep a measurement honest:

- **Measure in the configuration that the project measures in.** Give the control and the change the same
  configuration.
- **Validate in a run of its own.** Do not measure in that run.
- **Three runs for the control, one run for a change.** A run of more than one time gets no verdict against a
  control.
- **Read a change against the control's spread, not against one run.** A row moves between two runs of the same
  code. The settle rows and the noise rows move most: one run of them proves nothing.
- **Read the GPU time in a run of its own**, with no other load on the GPU.

## The reference

- Before you blame the renderer, check the reference: the same scene, the same inputs and real values. Read the
  gaps of the reference first.
- Never make the reference cheaper in a way that takes light away: fewer diffuse bounces, no caustics or an
  approximate GI.
- What the engine knows, a tool asks from the engine through a command. A tool holds no copy of an engine rule.
- **The look:** a look value is in the scene's data, which the engine and the reference tool both read
  ([The look](../PROJECT.md#the-look)). Never put a look value in the reference tool, in the comparison alone or in
  a fill that only the engine adds. The sun, the moon and the albedo of the materials keep real values.

## Rules from past faults

A rule holds while its fault can come back.

- Never bend a curve or a clamp in absolute units. The light of a scene runs over six orders of magnitude.
- A filter must not change the mean. Measure the mean before and after it.
- Light and shadow must not read only the screen. The exceptions that the project permits are in
  [Screen-space exceptions](../PROJECT.md#screen-space-exceptions).
- A history needs a count of its frames and a clamp that keeps the mean. Read it where the surface was, by its motion
  and the jitter's move.
- Blur a shadow by the width of its soft edge at that pixel, never by a fixed number of pixels. A shadow is sharp
  where it meets its caster.
- Do not raise the indirect specular towards edge-on on a surface that no reflection traces.

## The blind review

A reviewer that did not make the change judges the pictures of a visual tests run. It runs only when the user asks
for the visual tests. It gets the crops of the run and a list of faults, and not the code, the diff or your claims.

1. Collect the crops of each view and hour, with their captions.
2. Start a subagent in a fresh context. Give it the prompt below, the crops and the preview of each reference, and
   nothing else.
3. For each crop that names a fault, fix its cause, or give it to the user as a fault that fails the picture. Do not
   argue with an answer: a crop that you think is right goes to the user with the answer.

```text
You review pictures of a game renderer against a path-traced reference. Open each crop file below and look at it at
full size. In each crop, the renderer is on the left and the reference is on the right, unless its caption says
other. A yellow box marks the patch to judge. For each crop, give one line: the file, then each fault of this list
that you see in the box, or "none":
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
3. If the user asked for the visual tests: the run folder of the run on the state that you report, and its table
   against the control, before and after. If not, say that the visual tests did not run.
4. If the blind review ran: its answers, and what you did about each fault that it named.
5. The pictures: the side-by-side picture, still and in motion, at full size.
6. The frame time in each configuration that the budget names: the mean, the 99th percentile and the worst frame,
   against the budget. The GPU time of each pass that the change touched, before and after.
7. The source of each technique that the change ports: its name, file, commit and licence.
8. What you did not check. Name each fault that the eye sees as a FAIL ("No visible fault").
