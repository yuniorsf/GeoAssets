using Xunit.Abstractions;
using Xunit.Sdk;

namespace GeoAssets.Testing.Postgres;

/// <summary>
/// xUnit's own test framework, plus the assembly end xUnit 2 lacks for <see cref="ProcessDatabases"/> (XD01-564): when the
/// assembly's last test has finished, before the runner hears so, it stops the resources of
/// <see cref="ProcessDatabases.DisposeAtExit{T}"/> and drops the databases of <see cref="ProcessDatabases.CreateAsync"/>.
/// The process-exit handler alone is not enough: vstest kills the test host shortly after the run, while the drops are
/// still going. A suite using <see cref="ProcessDatabases"/> declares
/// <c>[assembly: TestFramework(ProcessDatabasesTestFramework.TypeName, ProcessDatabasesTestFramework.AssemblyName)]</c>.
/// </summary>
public sealed class ProcessDatabasesTestFramework(IMessageSink messageSink) : XunitTestFramework(messageSink)
{
    /// <summary>This type's full name, for <c>[assembly: TestFramework]</c>.</summary>
    public const string TypeName = "GeoAssets.Testing.Postgres.ProcessDatabasesTestFramework";

    /// <summary>This type's assembly name, for <c>[assembly: TestFramework]</c>.</summary>
    public const string AssemblyName = "GeoAssets.Testing.Postgres";

    /// <inheritdoc />
    protected override ITestFrameworkExecutor CreateExecutor(System.Reflection.AssemblyName assemblyName) =>
        new Executor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);

    private sealed class Executor(
        System.Reflection.AssemblyName assemblyName,
        ISourceInformationProvider sourceInformationProvider,
        IMessageSink diagnosticMessageSink)
        : XunitTestFrameworkExecutor(assemblyName, sourceInformationProvider, diagnosticMessageSink)
    {
        protected override void RunTestCases(
            IEnumerable<IXunitTestCase> testCases, IMessageSink executionMessageSink, ITestFrameworkExecutionOptions executionOptions) =>
            base.RunTestCases(testCases, new DropBeforeAssemblyFinished(executionMessageSink), executionOptions);
    }

    /// <summary>Forwards every message, running <see cref="ProcessDatabases.DropAllNow"/> before the assembly's finish.</summary>
    internal sealed class DropBeforeAssemblyFinished(IMessageSink inner) : Xunit.LongLivedMarshalByRefObject, IMessageSink
    {
        public bool OnMessage(IMessageSinkMessage message)
        {
            if (message is ITestAssemblyFinished) ProcessDatabases.DropAllNow();
            return inner.OnMessage(message);
        }
    }
}
