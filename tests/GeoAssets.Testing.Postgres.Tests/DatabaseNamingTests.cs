using FluentAssertions;
using Npgsql;
using Xunit;

namespace GeoAssets.Testing.Postgres.Tests;

/// <summary>The names the shared server gives databases and templates (XD01-525) — no container needed.</summary>
public sealed class DatabaseNamingTests
{
    [Fact]
    public void ATemplateName_ChangesWithTheAssembliesThatShapeIt_AndNotOtherwise()
    {
        static Task Build(string connectionString) => Task.CompletedTask;

        var plain = new DatabaseTemplate("shape", Build);
        var withNpgsql = new DatabaseTemplate("shape", Build, typeof(NpgsqlConnection));

        new DatabaseTemplate("shape", Build).DatabaseName.Should().Be(plain.DatabaseName);
        withNpgsql.DatabaseName.Should().NotBe(plain.DatabaseName);
        new DatabaseTemplate("other", Build).DatabaseName.Should().NotBe(plain.DatabaseName);
        plain.DatabaseName.Should().StartWith("tpl_shape_");
        plain.DatabaseName.Length.Should().BeLessThanOrEqualTo(63);
    }

    [Theory]
    [InlineData("bad key!")]
    [InlineData("a-key-that-is-far-too-long-for-a-template")]
    public void ATemplateKey_IsShortAndPlain(string key)
    {
        var act = () => new DatabaseTemplate(key, _ => Task.CompletedTask);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void NewDatabaseName_IsOwnedByThisProcess_Unique_AndFitsAPostgresIdentifier()
    {
        var name = PostgisServer.NewDatabaseName(new string('p', 80));

        name.Should().StartWith($"gt{Environment.ProcessId}x");
        name.Length.Should().BeLessThanOrEqualTo(63);
        PostgisServer.NewDatabaseName("same").Should().NotBe(PostgisServer.NewDatabaseName("same"));
        PostgisServer.NewDatabaseName("a-b c").Should().Contain("_a_b_c_");
    }
}
