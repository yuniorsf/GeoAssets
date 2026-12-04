using FluentAssertions;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace GeoAssets.Testing.Postgres.Tests;

/// <summary>
/// <see cref="ProcessDatabases"/> (XD01-564): databases a whole test process shares are dropped when it exits — the exit handler
/// is registered once, disposes the resources handed to it first, ignores every failure and drops every database. The handler
/// itself runs at exit; <see cref="ProcessDatabases.DropAllNow"/> is what it calls.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class ProcessDatabasesTests
{
    [Fact]
    public async Task TheExitHandler_IsRegisteredOnce_AndDisposesTheResourcesBeforeItDropsEveryDatabase_IgnoringFailures()
    {
        var server = await SharedPostgis.GetServerAsync();

        var first = await ProcessDatabases.CreateAsync("process_first");
        var second = await ProcessDatabases.CreateAsync("process_second", postgis: true);
        bool? existedWhenTheHostStopped = null;
        var host = ProcessDatabases.DisposeAtExit(new Probe(() => existedWhenTheHostStopped = Exists(server, first.Name)));
        ProcessDatabases.DisposeAtExit(new Probe(() => throw new InvalidOperationException("a resource that fails at exit")));

        ProcessDatabases.ExitHandlerRegistrations.Should().Be(1);
        ProcessDatabases.PendingNames.Should().Contain([first.Name, second.Name]);
        Exists(server, first.Name).Should().BeTrue();
        Exists(server, second.Name).Should().BeTrue();

        var act = ProcessDatabases.DropAllNow;

        act.Should().NotThrow();
        host.Disposed.Should().BeTrue();
        existedWhenTheHostStopped.Should().BeTrue("the resources are disposed before any database is dropped");
        Exists(server, first.Name).Should().BeFalse();
        Exists(server, second.Name).Should().BeFalse();
        ProcessDatabases.PendingNames.Should().BeEmpty();
        ProcessDatabases.ExitHandlerRegistrations.Should().Be(1);
    }

    [Fact]
    public async Task TheTestFramework_DropsEveryDatabase_BeforeItForwardsTheAssemblysFinish_AndForwardsEveryOtherMessageUntouched()
    {
        var server = await SharedPostgis.GetServerAsync();
        var database = await ProcessDatabases.CreateAsync("process_framework");
        bool? existedWhenForwarded = null;
        var inner = new RecordingSink(message =>
        {
            if (message is ITestAssemblyFinished) existedWhenForwarded = Exists(server, database.Name);
        });
        var sink = new ProcessDatabasesTestFramework.DropBeforeAssemblyFinished(inner);
        var other = new Xunit.Sdk.DiagnosticMessage("not the end");

        sink.OnMessage(other).Should().BeTrue();

        Exists(server, database.Name).Should().BeTrue("only the assembly's finish drops the databases");
        ProcessDatabases.PendingNames.Should().Contain(database.Name);

        sink.OnMessage(new AssemblyFinished()).Should().BeTrue();

        existedWhenForwarded.Should().BeFalse("the databases are dropped before the runner hears the assembly finished");
        Exists(server, database.Name).Should().BeFalse();
        ProcessDatabases.PendingNames.Should().NotContain(database.Name);
        inner.Messages.Should().HaveCount(2).And.StartWith(other);
    }

    private static bool Exists(PostgisServer server, string database)
    {
        using var connection = new NpgsqlConnection(server.AdminConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name)", connection);
        command.Parameters.AddWithValue("name", database);
        return command.ExecuteScalar() is true;
    }

    private sealed class Probe(Action dispose) : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose()
        {
            Disposed = true;
            dispose();
        }
    }

    private sealed class RecordingSink(Action<IMessageSinkMessage> onMessage) : LongLivedMarshalByRefObject, IMessageSink
    {
        public List<IMessageSinkMessage> Messages { get; } = [];

        public bool OnMessage(IMessageSinkMessage message)
        {
            onMessage(message);
            Messages.Add(message);
            return true;
        }
    }

    private sealed class AssemblyFinished : LongLivedMarshalByRefObject, ITestAssemblyFinished
    {
        public decimal ExecutionTime => 0m;

        public int TestsFailed => 0;

        public int TestsRun => 0;

        public int TestsSkipped => 0;

        public ITestAssembly TestAssembly => null!;

        public IEnumerable<ITestCase> TestCases => [];
    }
}
