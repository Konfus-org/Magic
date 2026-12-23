using Xunit.Sdk;
using Xunit.v3;

// Core has state for the whole process, as one process has one run: the log, the JSON dialect and the names of the
// components. Tests that run at the same time would see the lines and the names of each other.
[assembly: Parallelization(Mode = ParallelMode.None)]
