# Investigate

Find the cause first. Then fix it as a slice. The sections that this skill names are in [PROJECT.md](../PROJECT.md).

1. **Say what is wrong:** what occurs, what must occur, and where. If you cannot say both, ask.
2. **Reproduce it** with the smallest run that shows it (Commands): a headless run for an error or a crash, a
   screenshot for something that draws wrong, one test project for a test that fails. Open the screenshot and look at
   it. Keep that run as the check of the slice.

   If it does not occur again, say what you ran and ask for the steps. Do not fix what you did not see fail.
3. **Read the evidence** before the code: the log of the run and each `.crash` file (Commands, "Logs"). Start at the
   first error, not the last.
4. **Find the cause.** Follow the data back from where it is wrong to where it first goes wrong.
   - Test one idea at a time, with the cheapest check. For example, add a log line, use a smaller run, or read a
     value while the app runs with the console command `query <setting>`.
   - Before you change code, write the cause in one sentence, with its `file:line`.
5. **Fix it as a slice** ([slice skill](../slice/SKILL.md)).
   - Fix the cause, not the place where it shows. Fix its copies too (Implement).
   - The run that reproduced the fault is the check that the fix works.
6. If a fix fails two times, stop. Report what you tried and what you saw (When Blocked).

A question that only needs an answer is a `spike`. Put the cause in the summary. Nothing merges.
