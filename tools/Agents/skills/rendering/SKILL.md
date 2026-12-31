# Rendering

This skill holds the rules. Each name, command, view and value of the project is in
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

1. **The user judges each picture** (hard). No test and no agent says that a picture is right. Each change that can
   change a picture goes to the user as pictures from before and after the change
   ([The user's check of the picture](#the-users-check-of-the-picture)). The user approves it, denies it or gives
   feedback. The change is not done before the user approves it.
2. **No light leak** (hard). Light through a wall, a roof, a floor or a seam fails the picture at any hour, close up
   and far, still and in motion.
3. **No visible fault** (hard). A fault that you can see fails the picture and the branch, close up and far: a lit
   seam, a shimmer, a flicker, a blob, a dot, a line, a band, grain, a halo, a trail after a move, or a picture that
   changes while only the camera turns or moves. Only the exposure can adapt. Look over each part of each picture.
   In the report, name a fault a FAIL, never "open" or "a next step".
4. **Hold the frame budget** (hard). The budget judges the 99th percentile frame of each view, not the mean. A
   change over budget fails. A fix that costs frame time is not done until the frame is in budget again, or the user
   accepts the cost.
5. **Ported techniques only** (hard). Each technique is a port of a named, shipped implementation with a permissive
   license: MIT, BSD, Apache 2.0 or zlib. Never port GPL or LGPL code. Before you write the code, name the source,
   its file, its commit and its license ([cite-sources skill](../cite-sources/SKILL.md)). Keep the port close to the
   source: its names, its structure and its constants. A technique with no shipped source is the user's decision:
   ask before you write it.
6. **No hacks** (hard). Never hide a fault with a clamp, a constant of light, a shorter ray, more occlusion, a
   special case for a view or a value that only one picture needs. Fix the stage that makes the fault, not a later
   stage.
7. **No claim before the user's yes** (hard). Never write "fixed", "gone", "better" or "right" about a picture before
   the user approved its pictures. A build, a passing test or your own look at a screenshot proves nothing about the
   light. Write what you changed and what you saw, and name each fault that you see.
8. **Judge contrast, not brightness.** The relations in the light count: the darks against the brights, a room
   against its window, a shadow against the lit ground.
9. **Rank two versions** by their visible faults first, then by their relative contrast, then by their frame time.
10. **The look is the user's decision** ([Decisions that are the user's](#decisions-that-are-the-users)).

## The loop

1. Take the pictures from before the change, before the first edit
   ([The user's check of the picture](#the-users-check-of-the-picture)).
2. Find the cause with the [investigate skill](../investigate/SKILL.md). Do not fix from the code alone. A cause
   comes from a run that turned off one stage at a time and saw the fault go
   ([Debug views and stage settings](../PROJECT.md#debug-views-and-stage-settings)). A complex fix means that you do
   not know the cause yet.
3. Change one thing ("Ported techniques only", "No hacks"). Delete the code that the change makes dead. Commit the
   change alone.
4. Do the [Verification loop](#verification-loop).
5. Do [The user's check of the picture](#the-users-check-of-the-picture), and wait for the user's answer. Start the
   next slice only after the user approves.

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

## The user's check of the picture

Each change that can change a picture gets this check, also a refactor that must change nothing. The commands are in
[Pictures for the user](../PROJECT.md#pictures-for-the-user).

1. Choose the views: each held view that the change can touch, at each hour where it can show. Include a view
   indoors and a view outdoors when the change is in the light. When you cannot tell what a change touches, take
   every held view.
2. Take the picture **before**: on the code before the change, at each view and hour. Take it before the first edit,
   or from a worktree of the merge target.
3. Take the picture **after**: on the code with the change, with the same view, hour, window size and settle time.
   Two pictures that differ in one of these do not compare.
4. For a fault that shows only in motion, also take the frames of a move, before and after.
5. Look at each pair yourself, each part of it. Write down each difference and each fault that you see.
6. Send the user each pair at full size, the before beside the after, with its view and hour. Say what the change
   is, what you expect to differ, and what you saw.
7. Wait. The user approves, denies or gives feedback on the pictures:
   - **Approved:** the change is done.
   - **Denied:** the change does not stay. Take it out, or find the cause and start the loop again.
   - **Feedback:** act on it, then send the new pictures, with the same before.

A branch with a change to a picture does not go to the [finish skill](../finish/SKILL.md) before the user approved
the pictures of its last state.

## Agent rules

- **Each claim names a picture or a file of a run.** Open a picture before you say anything about it.
- **Look at a stage only through a debug view, and only through the commands of the app.** Do not edit a shader, a
  pass or a module to show a value for a time, and do not write a value into the picture in place of the light.
- **A missing debug view is a slice of its own.** Add it to the part that owns the data, with a name and a summary.
  Commit it before the fix that uses it.
- **Read the GPU time in a run of its own**, with no other load on the GPU, in the configuration that the project
  measures in.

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

## Decisions that are the user's

Do not choose these for the user: a value that changes how the picture looks, a tonemap, an exposure behavior, a
color grade, a pass limit and a new dependency. Ask with two to four choices, the recommended one first, each with a
picture and its measured cost.

## Report

Give the user:

1. The fault and the cause, with its file and line, and the run that proved it.
2. What changed, by commit.
3. The pictures: each view and hour, before and after, at full size, and the user's answer to them.
4. The frame time in each configuration that the budget names: the mean, the 99th percentile and the worst frame,
   against the budget. The GPU time of each pass that the change touched, before and after.
5. The source of each technique that the change ports: its name, file, commit and license.
6. What you did not check. Name each fault that the eye sees as a FAIL ("No visible fault").
