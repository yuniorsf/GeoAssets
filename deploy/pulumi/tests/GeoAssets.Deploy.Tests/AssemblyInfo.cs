using Xunit;

// Pulumi.Deployment.TestAsync uses a process-wide static Deployment.Instance; run test classes sequentially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
