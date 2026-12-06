# Timeouts

Do not run a command without a time limit.

1. Before you start a command, give it a time limit. Use one of these:
   - The timeout of the shell tool.
   - The time limit of a background task.
   - An option of the command.
2. Make the limit about two times the usual time of the command. If you do not know the usual time, use this table:

   | Command | Limit |
   | --- | --- |
   | One test project | 5 minutes |
   | All tests | 15 minutes |
   | A build, such as `dotnet build src/Magic.slnx` | 10 minutes |
   | `tools/Scripts/Run.ps1` | Its `-Seconds` and one minute more, or 11 minutes |
   | `tools/Scripts/Screenshot.ps1` | Two times its `-Seconds`, or 20 minutes |
   | `tools/Scripts/AgentTaskComplete.ps1` or `tools/Scripts/Validate.ps1` | 60 minutes |
   | `tools/Scripts/Profiling.ps1 -Minutes <n>`, which waits for the turn. The turn itself is `<n>` minutes, at most 20 | 11 minutes |
   | `tools/Scripts/FrameBudget.ps1` | 6 minutes |
   | `tools/Scripts/JudgeVisualTests.ps1` on the folder of a run | 2 minutes |
   | `tools/Scripts/VisualTests.ps1 -Tier Quick` for one view and hour | 10 minutes |
   | `tools/Scripts/VisualTests.ps1 -Tier Quick -Repeat 3` for a control of one view and hour | 20 minutes |
   | `tools/Scripts/VisualTests.ps1` for one view and hour | 90 minutes |
   | `tools/Scripts/VisualTests.ps1` for every view and hour | 7 hours |
   | One Cycles render of the test scene | 8 to 14 minutes |
   | The user's review | 4 hours |
   | One run of a worker of a swarm (`claude -p`) | 1 hour |
   | Other commands | 10 minutes |

   A script that runs Magic or the tests waits for a run slot, and while another worktree holds a profiling turn. If
   a command waits for a lock, a run slot or a profiling turn, add the time left on that wait to the limit.
3. If the tool has no limit and the command has no option for one, wrap the command:
   - In bash, use `timeout -k 10 <seconds> <command>`.
   - In PowerShell, use the lines below. For a script, the program is `pwsh` or `powershell`, with
     `-File <script>` in its arguments. On Linux and macOS, use `$p.Kill($true)` in place of `taskkill`.

     ```powershell
     $p = Start-Process <program> -ArgumentList <arguments> -NoNewWindow -PassThru -RedirectStandardOutput <log>
     $p | Wait-Process -Timeout <seconds> -ErrorAction SilentlyContinue
     if (-not $p.HasExited) { taskkill /T /F /PID $p.Id }
     ```

4. If a command that waits for the user gets to its limit, start it again with the same limit. An example is the
   user's review of the [finish skill](../finish/SKILL.md). Do not do step 5.
5. If another command gets to its limit, do these steps. For a run of a worker of a swarm, the coordinator splits its
   slice instead ([parallelize skill](../parallelize/SKILL.md)).
   1. Kill the command and each process that it started, for example an app that is still open.
   2. Tell the user what ran, for how long, and its last output.
   3. If its output shows progress, run it again one time, with a limit two times larger.
   4. If it gets to its limit again, the hang is a bug. Use the [investigate skill](../investigate/SKILL.md). Do not
      make the limit larger again.
