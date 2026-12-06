# Profiling

Measure before you change anything. Change one thing. Measure again with the same check. Report the numbers.

A **profiling turn** is a time in which one branch alone runs Magic and the tests, to profile or measure CPU, RAM or
GPU use. Other branches build only at idle priority ([Profiling.ps1](../../TOOLS.md#profilingps1)).

## Rules

- Measure only during a profiling turn. Take it with `tools/Scripts/Profiling.ps1 -Minutes <n>`, at most 20. In a
  swarm, end with `STATE: needs-profiling` to get a turn ([parallelize skill](../parallelize/SKILL.md)).
- Release the turn when you finish, also when you fail: `tools/Scripts/Profiling.ps1 -Release`.
- Build and run `Optimize`. Do not compare Debug numbers: Debug has overflow checks and no optimisation.
- For the frame budget, use `tools/Scripts/FrameBudget.ps1 -Configuration <configuration>`. It measures the 99th
  percentile frame at three held views of the cabin, and lists the passes that take the most GPU time
  ([Tools](../../TOOLS.md#framebudgetps1)).
- Attach a tool to the process of the app by its id. Do not let a tool start the app. The process id is
  `(Get-Process Magic | Where-Object Path -like '<worktree>*').Id`.
- For GPU and VRAM, do not use `-Headless`. A headless run can use a software device.
- Put traces and dumps in `Build/profiles/`. Delete them when you finish, unless the user wants them.
- Give each tool a time limit ([timeouts skill](../timeouts/SKILL.md)).

## The check run

Magic measures itself on its `Magic.*` meters and the `System.Runtime` meter of .NET
([Debugging](../../DEBUGGING.md#measuring)). The console command `query stats <category> --every <seconds>` logs
them.

```powershell
tools/Scripts/Run.ps1 -Configuration Optimize -Project <project> -Seconds 150 -Commands `
  'set Window.UnfocusedMaxFrameRate 0', 'set Window.MaxFrameRate 0', 'wait loaded', 'wait 10s', 'query stats all --every 20', 'wait 61s', 'exit'
```

- The window of the agent does not have the focus, so `Window.UnfocusedMaxFrameRate` caps it. The first command
  removes the cap. Keep `Window.IsVSyncOn` off.
- On a laptop with two GPUs, make sure that the GPU tag names the discrete GPU.

## The numbers

Read `magic.core.*`, `magic.gems.<gem>.*` and `dotnet.*`.

| Area | Instruments | What they tell |
| --- | --- | --- |
| Frame | `frame.duration`, `frame.work.duration`, `render.frame.duration` | Work near the frame time: CPU-bound. Work far below it: waits or pacing. |
| CPU | `step.duration`, `gem.hook.duration` | The step, gem and hook that take the time. |
| GPU | `gpu.frame.duration`, `gpu.pass.duration` | GPU frame near the frame time: GPU-bound. Start with the slowest pass. `query stats gpu` lists the passes. |
| VRAM | `gpu.memory.usage`, `gpu.memory.host`, `gpu.memory.driver_usage`, `gpu.memory.driver_budget`, `gpu.memory.blocks`, `gpu.memory.limit` | `usage` is the VRAM of the allocator's blocks, and `host` is their system RAM. Use `usage` against the limit, and `driver_usage` against `driver_budget` where the driver gives them. `blocks` counts the blocks held now, which the driver limits to a few thousand. `query vram` lists the resources that hold the most. |
| RAM | `process.memory.usage`, `gc.last_collection.memory.committed_size`, `gc.last_collection.heap.size` | Growth that does not stop is a leak. Process growth without heap growth is native. The stats window splits the RAM into the GC heap and the native and driver part. |
| Allocations | `gc.heap.total_allocated`, `gc.collections`, `gc.pause.time` | A steady frame allocates nearly nothing. Gen 0 collections during play mean per-frame allocations. |

## 1. Find the area

1. Use the check run as the check for every measurement.
2. Let the JIT, the startup work and the loads finish before you measure.
3. Do the run 3 times. A difference smaller than the spread between runs is noise.
4. On a laptop, keep it on mains power.
5. Read the numbers. For stutter, read the maximums, not the means.

## 2. Find the cause with a tool

Start the check run as a background task. Then find the process id.

**CPU**

1. Record 20 s: `dotnet-trace collect -p <id> --profile dotnet-sampled-thread-time --duration 00:00:00:20 -o Build/profiles/cpu.nettrace`.
2. Read it: `dotnet-trace report Build/profiles/cpu.nettrace topN -n 25`, then again with `--inclusive`.
3. Look at the methods of the threads that do the work, for example the main thread and the render thread. Ignore
   threads that wait.

**RAM and allocations**

- To find allocations in a hot path, read its code for these
  ([Performance](../../CODE_STANDARDS.md#performance)):
  - LINQ, closures, string formats and boxed values.
  - `params` arrays, and `new` arrays and classes.
  - `async`.
- To find a leak, take two heap dumps a few minutes apart:
  `dotnet-dump collect -p <id> --type Heap -o Build/profiles/a.dmp`. Compare the types that grow:
  `dotnet-dump analyze Build/profiles/a.dmp -c "dumpheap -stat" -c exit`. Find what holds one with
  `-c "gcroot <address>"`.

**GPU**

- Find the slowest passes with `query stats gpu`.
- On an NVIDIA GPU, sample it during the same 20 s:
  `1..40 | % { nvidia-smi --query-gpu=utilization.gpu,clocks.sm,clocks_event_reasons.active,pstate,power.draw,temperature.gpu,memory.used --format=csv,noheader; Start-Sleep -Milliseconds 500 }`.
  Low use in a GPU-bound frame means stalls between the CPU and the GPU. A throttle reason makes the run unfair: do it
  again.
- Look for these causes:
  - Passes over full-size targets that can be smaller, and wide formats.
  - Overdraw, and barriers that are wider than they must be.
  - Pipeline builds during play, and readbacks that wait for the same frame.

**VRAM**

- Compare `gpu.memory.usage` with `gpu.memory.limit`. Over the limit, the driver moves memory to system RAM, and the
  GPU time jumps.
- If `gpu.memory.usage` or `gpu.memory.host` grows each time the same world loads, a resource is not freed.

**Tools that the user runs**

RenderDoc (any GPU), Nsight Graphics (NVIDIA) and Radeon GPU Profiler (AMD) capture a frame. Windows Performance
Recorder (`wpr`, as administrator) records native and driver time. They start the app or need the user. Do not
install or start them. If the cause needs one, ask the user, with the exact steps.

## 3. Change and prove

1. Make one change. Follow the [Performance](../../CODE_STANDARDS.md#performance) rules.
2. Do the same check again: the same project, commands, configuration and machine state.
3. If the change does not move the number by more than the noise, revert it, unless it makes the code simpler.
4. Report a table: each metric, before and after (mean and maximum of 3 runs), and the change. Name the GPU, the
   configuration and the project.
