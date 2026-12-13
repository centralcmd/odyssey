using System.Reflection;
using System.Text.Json;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// The rate-limit defaults have one source, the options classes (issue #718, DU-12). Before, they were stated twice —
/// in each constructor and again in <c>appsettings.json</c> — and five sections bound in code had no entry there, so an
/// operator reading the file saw an incomplete list. The complete list now lives in <c>docs/deployment.md</c>, checked
/// here against the code.
/// </summary>
[Trait("Category", "SourceLint")]
public class RateLimitingConfigurationTests
{
    private const string Prefix = "RateLimiting:";

    /// <summary>Every options type bound from a <c>RateLimiting:*</c> section, with its section name.</summary>
    private static IReadOnlyList<(string Section, Type Type)> RateLimitOptions() =>
        typeof(IdentityRateLimitOptions).Assembly.GetTypes()
            .Select(type => (Type: type, Field: type.GetField("SectionName", BindingFlags.Public | BindingFlags.Static)))
            .Where(t => t.Field is { IsLiteral: true } && t.Field.GetRawConstantValue() is string name && name.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(t => ((string)t.Field!.GetRawConstantValue()!, t.Type))
            .OrderBy(t => t.Item1, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void Appsettings_restates_no_rate_limit_default()
    {
        using var appsettings = JsonDocument.Parse(SourceTree.ReadAllText("Odyssey.Api", "appsettings.json"));

        Assert.False(appsettings.RootElement.TryGetProperty("RateLimiting", out _),
            "appsettings.json carries a RateLimiting section; the defaults belong in the options classes alone.");
    }

    [Fact]
    public void The_deployment_guide_lists_every_section_with_its_code_default()
    {
        var guide = SourceTree.ReadAllText("docs", "deployment.md");
        var sections = RateLimitOptions();

        // 22 sections when this guard was added; a new one must also gain its row in the guide.
        Assert.Equal(22, sections.Count);
        foreach (var (section, type) in sections)
        {
            var options = Activator.CreateInstance(type)!;
            var permit = (int)type.GetProperty("PermitLimit")!.GetValue(options)!;
            var window = (int)type.GetProperty("WindowSeconds")!.GetValue(options)!;

            Assert.Contains($"| `{section}` | {permit} | {window} |", guide, StringComparison.Ordinal);
        }

        Assert.Equal(sections.Count, guide.Split($"| `{Prefix}").Length - 1);
    }
}
