using Xunit.Sdk;
using Xunit.v3;

// A run gives Core state for the whole process, such as the JSON contracts of its gems. Two runs at one time would
// see the state of each other.
[assembly: Parallelization(Mode = ParallelMode.None)]
