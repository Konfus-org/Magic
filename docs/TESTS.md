# Tests

The unit tests check one class at a time, in Core, in the host and in the gems.

An agent writes a new test only when the user asks for one ([AGENTS.md](../AGENTS.md)).

## Run the tests

- To run all the tests, run `tools/Scripts/Validate.ps1 -Only Test`. It runs them against the last build.
- To run one test project, run `dotnet test --project <the csproj of the test project>`.

## Test projects

- `tests/` has the same folders as `src/`. Each tested project has one xunit test project, in the folder that its
  own folder has in `src/`: `tests/Core` for Core, `tests/Host` for the host, and `tests/Gems/<Gem>` for a gem. The
  name of the test project is the name of that folder and `.Tests`.
- `tests/Analyzers` tests the house rules of `tools/Analyzers`, over source text in memory.
- A gem gets a test project only when it has types with behavior.
- `tests/Samples` has the tests of the scripts of the samples, in `samples/Code`.
- `tests/Testing` holds what the test files share, and no tests: the fakes of the edges that a test must not
  use, such as the disk and the GPU, and Core's objects for the test of a gem, which only Core can make.
- The test classes of a project run at the same time. Give a run the world in memory of `FakeEcs`, as a `CliRun` does.
  Two kinds of tests are the exception:
  - The tests that make a world with the ArchEcs gem: Arch keeps its worlds and its component types in static tables,
    and only one thread at a time can change them. Give their classes `[Collection<ArchWorlds>]`. A project where each
    test makes such a world turns the parallel run off (`Serial.cs`).
  - The tests that make a context of Dear ImGui: it keeps the one that its calls use in a static pointer. Give their
    classes `[Collection<ImGuiContexts>]`.
- A test project references the project that it tests with a plain `<ProjectReference>`.
- The tests must pass on all supported operating systems ([Cross platform](CODE_STANDARDS.md#cross-platform)).

## What a test covers

- **One unit:** A test checks one class. Where the unit has no behavior without a run of Magic, such as a command
  of the CLI, the test starts a run in memory as its arrange step, and still checks one behavior.
- **No I/O:** A test does not use the file system, the network, the clock or an unseeded `Random`. A test can load a
  native library only when the code that it tests calls that library.
- **No fixture:** A test class has no fields, except constants. Each test makes the object and the data that it checks.
- **Tested project only:** Check what the tested project can see: a return value, an event, or a call that a fake
  received. A test project can use the internal members of the project that it tests, through `InternalsVisibleTo` in
  the csproj of that project. Do not use reflection or private state. The tests of the host are an
  exception: the host loads the code of the gems, so its tests compile small assemblies in memory and load them. The
  csproj of these tests turns the ban on reflection off for that.
- **Nothing added for a test:** Do not add a member or an interface, or make a member more visible, only so that a
  test can get to it.
- **Our code only:** Do not test framework code or third-party code. Test the code that we wrote on top of it.
- **No shared state:** Do not use static mutable state. A test must not leave state for the next test. A test must not
  depend on the test order, because the test classes run at the same time.
- **Its own log:** A test that checks the log makes its own `Log`, or takes the one of its run from `TestRun.Get`, and
  gives it a sink or reads its counts.

## How to write a test

- **One class, one file:** `FooTests.cs` tests `Foo`. Put the file in the test project and folder that match the source
  file.
- **Shared code in one place:** A test file does not use the code of another test file. Write a fake that one file
  needs as a small private class in that file. A fake that more than one file needs goes in `tests/Testing`, also when
  the files are in one test project.
- **One behavior:** A test checks one behavior of one method or property. If the test name needs "and", make two
  tests.
- **Arrange, act, assert:** A test has one arrange part, one act part and one assert part, in that order. Put a blank
  line between the parts.
- **Fails first:** When a test is asked for with a fix, write it first. Make sure that it fails without the fix.
- **A sentence as the name:** The name of a test is a sentence that says the behavior, for example
  `AFailureSaysWhy`.
- **`[Theory]` for many inputs:** To check one behavior with different inputs, use `[Theory]` with `[InlineData]`. Do
  not use a loop in one test.
- **No start values:** Do not test the value that a property has at the start. Test the behavior that changes the
  state, and the checks that reject bad input.
- **Behavior, not text:** Do not check exact log lines, window layouts or other text. Do not copy the implementation
  to get the expected value.
- **Fakes only at the edge:** Make fakes only for the interfaces at the edge, for example `IFileSystem`. Use the real
  types for plain data and math. A fake replaces what can fail with no fault of ours. Do not make a fake of a type
  that we wrote only to make a test shorter.
