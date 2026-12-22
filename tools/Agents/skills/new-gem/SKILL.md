# New gem

A gem is a plugin: a part that a project adds or replaces. The template, the commands and the places of the project
are in [New gem](../PROJECT.md#new-gem) of PROJECT.md.

1. **Make sure that it must be a gem.**
   - First, look for a gem or a service of the engine that does the job, or can do it after a small change.
   - A new gem is a decision. Get the user's yes ([Decisions](../slice/SKILL.md#decisions)).
   - Name the gem for its role.
2. **Make the gem from the template.** Do not write its project files by hand.
3. **Write the gem** as the code standards of the project say.
4. **Write its doc** where the project keeps the docs of its gems. Say what a user of the gem must know
   ([ste-docs skill](../ste-docs/SKILL.md)).
5. **Run it.** Add it to a sample that shows it, so that validation runs it.
