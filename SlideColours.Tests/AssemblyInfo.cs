using Xunit;

// AppSettings.OverridePath and LoadProblem are process-wide, so these tests must not overlap.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
