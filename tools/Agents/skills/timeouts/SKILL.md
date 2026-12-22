# Timeouts

Do not run a command without a time limit.

1. Before you start a command, give it a time limit. Use one of these:
   - The timeout of the shell tool.
   - The time limit of a background task.
   - An option of the command.
2. Make the limit about two times the usual time of the command. If you do not know the usual time, use the limit
   of the project for that command ([Time limits](../PROJECT.md#time-limits) of PROJECT.md). A command that is not
   there gets 10 minutes. If a command waits for a lock or a turn, add the time left on that wait to the limit.
3. If the tool has no limit and the command has no option for one, wrap the command:
   - In bash, use `timeout -k 10 <seconds> <command>`.
   - In PowerShell, use the lines below. For a script, the program is `pwsh` or `powershell`, with
     `-File <script>` in its arguments. On Linux and macOS, use `$p.Kill($true)` in place of `taskkill`.

     ```powershell
     $p = Start-Process <program> -ArgumentList <arguments> -NoNewWindow -PassThru -RedirectStandardOutput <log>
     $p | Wait-Process -Timeout <seconds> -ErrorAction SilentlyContinue
     if (-not $p.HasExited) { taskkill /T /F /PID $p.Id }
     ```

4. If a command that waits for the user gets to its limit, start it again with the same limit. Do not do step 5.
5. If another command gets to its limit, do these steps. The run of a worker of a swarm is the exception
   ([parallelize skill](../parallelize/SKILL.md), "Stopped workers").
   1. Kill the command and each process that it started, for example an app that is still open.
   2. Tell the user what ran, for how long, and its last output.
   3. If its output shows progress, run it again one time, with a limit two times larger.
   4. If it gets to its limit again, the hang is a bug. Use the [investigate skill](../investigate/SKILL.md). Do not
      make the limit larger again.
