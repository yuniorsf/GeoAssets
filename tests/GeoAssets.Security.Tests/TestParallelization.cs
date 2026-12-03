using Xunit;

// XD01-470: every test class in this assembly uses SecurityTestContainerFixture's one shared PostgreSQL container, and
// several truncate and reseed the same tables ("ServiceOrders" and what cascades from it, geo_entity). With xUnit's
// default per-class parallelization one class's truncation interleaves with another's inserts and assertions, so the
// whole assembly runs serially — which also covers any class added later.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
