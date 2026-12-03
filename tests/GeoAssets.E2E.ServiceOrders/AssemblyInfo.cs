// The stack is one shared resource (one database, one broker, one gateway rate-limit bucket per caller): the classes run one
// after another, and each test that wants concurrency (the ledger races) makes it itself.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
