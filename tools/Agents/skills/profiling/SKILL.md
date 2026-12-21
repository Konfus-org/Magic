# Profiling

Measure before you change anything. Change one thing. Measure again with the same check. Report the numbers.

A **profiling turn** is a time in which one branch alone runs the app and the tests. The commands, the check run,
the instruments and the folders of the project are in [Profiling](../PROJECT.md#profiling) of PROJECT.md.

## Rules

- Measure only during a profiling turn. A worker of a swarm first ends with `needs-profiling`
  ([WORKER.md](../parallelize/WORKER.md)).
- Release the turn when you finish, also when you fail.
- Build and run the configuration that the project measures in. Do not compare the numbers of a debug build.
- Attach a tool to the process of the app by its id. Do not let a tool start the app.
- For GPU and VRAM, run with a window. A headless run can use a software device.
- Put traces and dumps in the profiles folder. Delete them when you finish, unless the user wants them.

## The numbers

| Area | What the numbers tell |
| --- | --- |
| Frame | Work near the frame time: CPU-bound. Work far below it: waits or pacing. |
| CPU | The step, module and hook that take the time. |
| GPU | GPU frame near the frame time: GPU-bound. Start with the slowest pass. |
| VRAM | Compare the use with the limit. Over the limit, the driver moves memory to system RAM, and the GPU time jumps. |
| RAM | Growth that does not stop is a leak. Process growth without heap growth is native. |
| Allocations | A steady frame allocates nearly nothing. Gen 0 collections during play mean per-frame allocations. |

## 1. Find the area

1. Use the check run of the project as the check for every measurement. Remove each cap on the frame rate.
2. Let the JIT, the startup work and the loads finish before you measure.
3. Do the run 3 times. A difference smaller than the spread between runs is noise.
4. On a laptop, keep it on mains power, and make sure that the run uses the discrete GPU.
5. Read the numbers. For stutter, read the maximums, not the means.

## 2. Find the cause with a tool

Start the check run as a background task. Then find the process id.

**CPU**

1. Record 20 s: `dotnet-trace collect -p <id> --profile dotnet-sampled-thread-time --duration 00:00:00:20 -o <profiles>/cpu.nettrace`.
2. Read it: `dotnet-trace report <profiles>/cpu.nettrace topN -n 25`, then again with `--inclusive`.
3. Look at the methods of the threads that do the work, for example the main thread and the render thread. Ignore
   threads that wait.

**RAM and allocations**

- To find allocations in a hot path, read its code for these, with the performance rules of the project's code
  standards:
  - LINQ, closures, string formats and boxed values.
  - `params` arrays, and `new` arrays and classes.
  - `async`.
- To find a leak, take two heap dumps a few minutes apart:
  `dotnet-dump collect -p <id> --type Heap -o <profiles>/a.dmp`. Compare the types that grow:
  `dotnet-dump analyze <profiles>/a.dmp -c "dumpheap -stat" -c exit`. Find what holds one with
  `-c "gcroot <address>"`.

**GPU**

- Find the slowest passes.
- On an NVIDIA GPU, sample it during the same 20 s:
  `1..40 | % { nvidia-smi --query-gpu=utilization.gpu,clocks.sm,clocks_event_reasons.active,pstate,power.draw,temperature.gpu,memory.used --format=csv,noheader; Start-Sleep -Milliseconds 500 }`.
  Low use in a GPU-bound frame means stalls between the CPU and the GPU. A throttle reason makes the run unfair: do it
  again.
- Look for these causes:
  - Passes over full-size targets that can be smaller, and wide formats.
  - Overdraw, and barriers that are wider than they must be.
  - Pipeline builds during play, and readbacks that wait for the same frame.

**VRAM**

- If the use of GPU memory grows each time the same world loads, a resource is not freed.

**Tools that the user runs**

RenderDoc (any GPU), Nsight Graphics (NVIDIA) and Radeon GPU Profiler (AMD) capture a frame. Windows Performance
Recorder (`wpr`, as administrator) records native and driver time. They start the app or need the user. Do not
install or start them. If the cause needs one, ask the user, with the exact steps.

## 3. Change and prove

1. Make one change. Follow the performance rules of the project's code standards.
2. Do the same check again: the same project, commands, configuration and machine state.
3. If the change does not move the number by more than the noise, revert it, unless it makes the code simpler.
4. Report a table: each metric, before and after (mean and maximum of 3 runs), and the change. Name the GPU, the
   configuration and the project.
