using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-571: GeoAssets.MAUI must build with the Razor SDK so its .razor files are compiled; these checks read the
/// repository files only.
/// </summary>
public sealed class MauiRazorCompilationTests
{
    private static readonly string[] RequiredComponents =
    [
        "WebApp.razor",
        "Pages/MauiLogin.razor",
        "Pages/FieldWorkChecklist.razor",
        "Pages/FieldWorkExecution.razor",
        "Pages/PoleCensusInspection.razor",
    ];

    [Fact]
    public void Csproj_UsesRazorSdk()
    {
        LoadCsproj().Root!.Attribute("Sdk")?.Value.Should().Be("Microsoft.NET.Sdk.Razor");
    }

    [Fact]
    public void Csproj_DoesNotImportStaticWebAssetsSdkTwice()
    {
        LoadCsproj().Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "Sdk", StringComparison.Ordinal))
            .Where(e => string.Equals((string?)e.Attribute("Name"), "Microsoft.NET.Sdk.StaticWebAssets", StringComparison.Ordinal))
            .Should().BeEmpty();
    }

    [Fact]
    public void Csproj_HasRequireRazorCompilationGuardTarget()
    {
        var target = LoadCsproj().Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "Target", StringComparison.Ordinal))
            .SingleOrDefault(e => string.Equals((string?)e.Attribute("Name"), "GeoAssetsRequireRazorCompilation", StringComparison.Ordinal));

        target.Should().NotBeNull();
        ((string?)target!.Attribute("BeforeTargets")).Should().Be("CoreCompile");
        target.Elements()
            .Where(e => string.Equals(e.Name.LocalName, "Error", StringComparison.Ordinal))
            .Should().Contain(e => ((string?)e.Attribute("Condition") ?? string.Empty).Contains("UsingMicrosoftNETSdkRazor", StringComparison.Ordinal));
    }

    [Fact]
    public void ImportsRazor_Exists()
    {
        File.Exists(Path.Combine(MauiDirectory(), "_Imports.razor")).Should().BeTrue();
    }

    [Fact]
    public void EveryRazorComponent_HasCodeBehindSibling()
    {
        var components = FindComponents();
        var relative = components.Select(c => Path.GetRelativePath(MauiDirectory(), c).Replace('\\', '/')).ToList();

        relative.Should().Contain(RequiredComponents);

        var violations = components.Where(c => !File.Exists(c + ".cs"))
            .Select(c => Path.GetRelativePath(MauiDirectory(), c))
            .ToList();
        violations.Should().BeEmpty();
    }

    [Fact]
    public void EveryCodeBehind_DeclaresPublicSealedPartialClass()
    {
        var components = FindComponents();
        components.Should().NotBeEmpty();

        var violations = new List<string>();
        foreach (var component in components)
        {
            var codeBehind = component + ".cs";
            if (!File.Exists(codeBehind))
            {
                continue;
            }

            var className = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(codeBehind));
            var pattern = @"\bpublic\s+sealed\s+partial\s+class\s+" + Regex.Escape(className) + @"\b";
            if (!Regex.IsMatch(File.ReadAllText(codeBehind), pattern, RegexOptions.None, TimeSpan.FromSeconds(5)))
            {
                violations.Add(Path.GetRelativePath(MauiDirectory(), codeBehind));
            }
        }

        violations.Should().BeEmpty();
    }

    private static List<string> FindComponents()
    {
        var root = MauiDirectory();
        return Directory.EnumerateFiles(root, "*.razor", SearchOption.AllDirectories)
            .Where(f => !string.Equals(Path.GetFileName(f), "_Imports.razor", StringComparison.Ordinal))
            .Where(f =>
            {
                var segments = Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return !segments.Any(s => string.Equals(s, "bin", StringComparison.Ordinal) || string.Equals(s, "obj", StringComparison.Ordinal));
            })
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static XDocument LoadCsproj() =>
        XDocument.Load(Path.Combine(MauiDirectory(), "GeoAssets.MAUI.csproj"));

    private static string MauiDirectory() => Path.Combine(FindRepositoryRoot(), "apps", "GeoAssets.MAUI");

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("GeoAssets.sln not found above the test output.");
    }
}
