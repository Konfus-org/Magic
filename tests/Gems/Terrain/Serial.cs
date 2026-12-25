using Xunit.Sdk;
using Xunit.v3;

// The log is one for the whole process. Tests that run at the same time would see the lines of each other.
[assembly: Parallelization(Mode = ParallelMode.None)]
