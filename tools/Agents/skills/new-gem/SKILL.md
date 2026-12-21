# New gem

1. **Make sure that it must be a gem.** A gem is a part that a project adds or replaces
   ([Code Standards](../../../../docs/CODE_STANDARDS.md#gems-hooks-and-services)).
   - First, look for a gem or a Core service that does the job, or can do it after a small change.
   - A new gem is a decision. Get the user's yes ([PROJECT.md](../PROJECT.md#decisions)).
   - Name the gem for its role.
2. **Make the gem from the template.** From the repository root, run `Magic new gem <Name> -o src/Gems/<Name>`
   ([Templates](../../../../docs/TOOLS.md#templates)). Only its csproj gives its `Description`, `Version` and `Authors`.
   For a gem that calls a C library, add `--native` and its options ([A gem that calls a C
   library](../../../../docs/TOOLS.md#a-gem-that-calls-a-c-library)).
3. **Write the gem** as [Gems, hooks and services](../../../../docs/CODE_STANDARDS.md#gems-hooks-and-services) says. A
   C# binding to a C library follows the [native libraries](../../../../docs/GEMS.md#native-libraries) rules.
4. **Write its section** in [Gems](../../../../docs/GEMS.md). Do not write a README. Say what a user of the gem must
   know ([PROJECT.md](../PROJECT.md#documentation-rules)).
5. **Run it.** Add it to the gems of `samples/Samples.magic`, and add a domain under `samples/Domains/` that shows
   it. Then validation runs it.
