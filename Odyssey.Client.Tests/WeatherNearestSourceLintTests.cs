using System.Text.RegularExpressions;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Issue #668 AC 2 and AC 8: the client keeps no trace of the manual place → point link, and no weather copy restates
/// the server's cutoff or the Nearby places cap. Both reach the client on each response (<c>maxDistanceKm</c>,
/// <c>limit</c>), so a literal would drift the moment an Admin changes the setting.
/// </summary>
[Trait("Category", "SourceLint")]
public sealed partial class WeatherNearestSourceLintTests
{
    private static readonly string[] RetiredNames =
    [
        "WeatherPointLinkDialog", "WeatherPointUnlinkDialog", "LinkedLocationCount", "AnnounceLinked", "LinkedLocationsFollowMove",
        "SetWeatherPointAsync", "LinkedLocationsAsync",
    ];

    /// <summary>
    /// Literals that name a distance on purpose: a sub-kilometre reading, and the MET station radii (issue #657),
    /// which are MET's own fixed search distances, not the nearest-point cutoff.
    /// </summary>
    private static readonly string[] AllowedLiterals =
    [
        "\"less than 1 km\"",
        "\"No MET Norway station measures this point — none for temperature within 25 km, precipitation within 15 km or wind within 30 km — so there is no weather history. Forecasts are not affected.\"",
    ];

    [Fact]
    public void No_link_era_name_survives_in_the_client()
    {
        var offenders = ClientFiles(ClientSource.Root)
            .SelectMany(f => RetiredNames.Where(n => File.ReadAllText(f).Contains(n, StringComparison.Ordinal)).Select(n => $"{Rel(f)}: {n}"))
            .ToList();
        Assert.True(offenders.Count == 0, $"Retired link names in: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Weather_copy_names_no_cutoff_or_cap_literal()
    {
        var files = ClientFiles(Path.Combine(ClientSource.Root, "Pages", "Weather"))
            .Concat(ClientFiles(Path.Combine(ClientSource.Root, "Pages", "Journal")).Where(f => Path.GetFileName(f).StartsWith("LocationsPage", StringComparison.Ordinal)))
            .ToList();
        Assert.True(files.Count >= 20, $"The lint's scan set shrank to {files.Count} files.");

        var offenders = new List<string>();
        foreach (var file in files)
        {
            var code = Comments().Replace(File.ReadAllText(file), string.Empty);
            foreach (Match literal in StringLiteral().Matches(code))
            {
                if (!AllowedLiterals.Contains(literal.Value) && (DigitKm().IsMatch(literal.Value) || Cap().IsMatch(literal.Value)))
                {
                    offenders.Add($"{Rel(file)}: {literal.Value}");
                }
            }
        }

        Assert.True(offenders.Count == 0, $"Weather copy restates a server value: {string.Join(" | ", offenders)}");
    }

    private static IEnumerable<string> ClientFiles(string root) =>
        Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string Rel(string file) => Path.GetRelativePath(ClientSource.Root, file);

    [GeneratedRegex(@"@\*.*?\*@|/\*.*?\*/|//[^\n]*", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"""(?:[^""\\\n]|\\.)*""")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"\d\s*km\b")]
    private static partial Regex DigitKm();

    [GeneratedRegex(@"(?<![\w.%-])200(?![\w.%])")]
    private static partial Regex Cap();
}
