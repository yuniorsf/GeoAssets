using Xunit;

// Hosts started in one process share the process' meters by name: one test at a time, so no other host adds to the counts a
// test asserts (see GeoAssets.Testing.Telemetry.TelemetryCapture).
[assembly: CollectionBehavior(DisableTestParallelization = true)]
