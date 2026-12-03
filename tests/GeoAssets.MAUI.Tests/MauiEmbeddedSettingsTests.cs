using System.Reflection;
using FluentAssertions;
using GeoAssets.MAUI.Extensions;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GeoAssets.MAUI.Tests;

public sealed class MauiEmbeddedSettingsTests
{
    private const string Base = "GeoAssets.MAUI.Tests.EmbeddedSettings.base.json";
    private const string Local = "GeoAssets.MAUI.Tests.EmbeddedSettings.local.json";
    private const string Absent = "GeoAssets.MAUI.Tests.EmbeddedSettings.absent.json";

    private static readonly Assembly TestAssembly = typeof(MauiEmbeddedSettingsTests).Assembly;

    private static IConfigurationRoot Build(params string[] resourceNames) =>
        new ConfigurationBuilder().AddEmbeddedJsonResources(TestAssembly, resourceNames).Build();

    [Fact]
    public void Base_only_reads_values_from_base()
    {
        var config = Build(Base);

        config["AzureAdCiamMaui:Authority"].Should().Be("https://base.example/tenant");
        config["AzureAdCiamMaui:ClientId"].Should().Be("base-client");
        config["GeoAssetsServer:BaseUrl"].Should().Be("http://localhost:5070");
        config["GeoAssetsServer:RouteScopes:0:PathPrefix"].Should().Be("/api/v/neutral-operator/");
        config["GeoAssetsServer:RouteScopes:0:Scope"].Should().BeEmpty();
    }

    [Fact]
    public void Local_after_base_overrides_only_its_keys()
    {
        var config = Build(Base, Local);

        config["AzureAdCiamMaui:ClientId"].Should().Be("local-client");
        config["GeoAssetsServer:RouteScopes:0:Scope"].Should().Be("api://local/access_as_user");
        config["AzureAdCiamMaui:Authority"].Should().Be("https://base.example/tenant");
        config["GeoAssetsServer:BaseUrl"].Should().Be("http://localhost:5070");
        config["GeoAssetsServer:RouteScopes:0:PathPrefix"].Should().Be("/api/v/neutral-operator/");
    }

    [Fact]
    public void Missing_resources_are_skipped()
    {
        var config = Build(Absent, Base, Absent, Local, Absent);

        config["AzureAdCiamMaui:ClientId"].Should().Be("local-client");
        config["AzureAdCiamMaui:Authority"].Should().Be("https://base.example/tenant");
    }

    [Fact]
    public void No_resource_names_builds_an_empty_configuration()
    {
        Build().AsEnumerable().Should().BeEmpty();
    }

    [Fact]
    public void Returns_the_same_builder_and_contents_survive_a_later_build()
    {
        var builder = new ConfigurationBuilder();

        var returned = builder.AddEmbeddedJsonResources(TestAssembly, Base);
        var config = builder.Build();

        returned.Should().BeSameAs(builder);
        config["AzureAdCiamMaui:ClientId"].Should().Be("base-client");
    }

    [Fact]
    public void Null_arguments_throw()
    {
        var builder = new ConfigurationBuilder();

        FluentActions.Invoking(() => MauiEmbeddedSettings.AddEmbeddedJsonResources(null!, TestAssembly, Base))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => builder.AddEmbeddedJsonResources(null!, Base))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => builder.AddEmbeddedJsonResources(TestAssembly, null!))
            .Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void App_resource_names_are_the_embedded_logical_names()
    {
        MauiEmbeddedSettings.AppSettingsResourceName.Should().Be("GeoAssets.MAUI.appsettings.json");
        MauiEmbeddedSettings.LocalAppSettingsResourceName.Should().Be("GeoAssets.MAUI.appsettings.Local.json");
    }
}
