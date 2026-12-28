using Xunit.Sdk;
using Xunit.v3;

// Each test here makes a world with Arch. Arch keeps its worlds and its component types in static tables, and only one
// thread at a time can change them.
[assembly: Parallelization(Mode = ParallelMode.None)]
