using Xunit;

// Several tests touch FileUtils' static content-directory override, so classes run in turn.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
