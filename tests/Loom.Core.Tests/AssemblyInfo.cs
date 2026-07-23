using Xunit;

// Some tests redirect Console.Out/Console.Error to capture output (dry-run plans, redacted
// logs, Azure DevOps logging commands). Console is process-global state, so those tests need
// the whole assembly running sequentially rather than xUnit's default cross-class parallelism.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
