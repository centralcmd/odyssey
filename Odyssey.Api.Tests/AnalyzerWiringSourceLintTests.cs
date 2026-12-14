using System.Xml.Linq;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// The ODY rules (<c>Odyssey.Analyzers</c>, issue #719 OT-4) guard only the projects they are attached to, and they are
/// attached in one place: <c>Directory.Build.props</c>. If that reference went, every rule would pass by never running,
/// so this pins it: the reference is an analyzer, its condition is the one this test evaluates, and that condition
/// leaves out only the analyzer itself and the test projects.
/// </summary>
[Trait("Category", "SourceLint")]
public class AnalyzerWiringSourceLintTests
{
    private const string ExpectedCondition =
        "!$(MSBuildProjectName.StartsWith('Odyssey.Analyzers')) and !$(MSBuildProjectName.Contains('Tests'))";

    [Fact]
    public void Directory_build_props_attaches_the_analyzer_as_an_analyzer()
    {
        var reference = AnalyzerReference();

        Assert.Equal("Analyzer", (string?)reference.Attribute("OutputItemType"));
        Assert.Equal("false", (string?)reference.Attribute("ReferenceOutputAssembly"));
        // Without it the Aspire host takes the analyzer for a service to orchestrate and fails the build (ASPIRE004).
        Assert.Equal("false", (string?)reference.Attribute("IsAspireProjectResource"));
        Assert.Equal(ExpectedCondition, (string?)reference.Parent!.Attribute("Condition"));
    }

    [Fact]
    public void Every_production_project_in_the_solution_gets_the_analyzer()
    {
        var production = SolutionProjects()
            .Where(path => !File.ReadAllText(path).Contains("Microsoft.NET.Test.Sdk", StringComparison.Ordinal))
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name != "Odyssey.Analyzers")
            .ToList();

        Assert.Contains("Odyssey.Core", production);
        Assert.Contains("Odyssey.Client", production);
        Assert.Contains("Odyssey.Dtos", production);
        // The condition, as pinned above, read for each project name.
        Assert.All(production, name => Assert.False(
            name!.StartsWith("Odyssey.Analyzers", StringComparison.Ordinal) || name.Contains("Tests", StringComparison.Ordinal),
            $"{name} is a production project but the Directory.Build.props condition leaves it without the analyzer."));
    }

    [Fact]
    public void No_project_takes_the_analyzer_reference_out_again()
    {
        var offenders = SolutionProjects()
            .Where(path => XDocument.Load(path).Descendants("ProjectReference")
                .Any(r => ((string?)r.Attribute("Remove") ?? string.Empty).Contains("Odyssey.Analyzers", StringComparison.Ordinal)))
            .Select(SourceTree.Relative)
            .ToList();

        Assert.Empty(offenders);
    }

    private static XElement AnalyzerReference() =>
        Assert.Single(
            XDocument.Load(SourceTree.File("Directory.Build.props")).Descendants("ProjectReference"),
            r => ((string?)r.Attribute("Include") ?? string.Empty).EndsWith("Odyssey.Analyzers/Odyssey.Analyzers.csproj", StringComparison.Ordinal));

    private static List<string> SolutionProjects()
    {
        var projects = File.ReadAllLines(SourceTree.File("Odyssey.sln"))
            .Where(line => line.StartsWith("Project(", StringComparison.Ordinal))
            .Select(line => line.Split(',')[1].Trim().Trim('"').Replace('\\', Path.DirectorySeparatorChar))
            .Where(path => path.EndsWith(".csproj", StringComparison.Ordinal))
            .Select(path => SourceTree.File(path))
            .ToList();
        Assert.NotEmpty(projects);
        return projects;
    }
}
