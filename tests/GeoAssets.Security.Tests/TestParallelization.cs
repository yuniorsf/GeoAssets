using Xunit;

// XD01-470 ran this whole assembly serially: every class used one shared PostgreSQL database and several truncate and
// reseed the same tables ("ServiceOrders" and what cascades from it, geo_entity). Since XD01-525 every class takes databases
// of its own on the shared server (copies of migrated templates, SecurityTestContainerFixture.CreateDatabaseAsync) except the
// classes of the SecuritySharedDatabase collection, which share SecurityTestContainerFixture.EnsureStartedAsync's database
// and run one after another; the classes run in parallel again, at most this many at once — each boots hosts and migrates.
[assembly: CollectionBehavior(MaxParallelThreads = 4)]
