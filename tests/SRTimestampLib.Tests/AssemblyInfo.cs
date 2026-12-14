using Xunit;
using Xunit.Sdk;
using Xunit.v3;

// Several tests touch FileUtils' static content-directory override, so classes run in turn.
[assembly: Parallelization(Mode = ParallelMode.None)]
