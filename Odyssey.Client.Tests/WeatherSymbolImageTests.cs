using System.Text.RegularExpressions;
using Odyssey.Client.Pages.Weather;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The vendored MET Norway weather glyphs (<c>wwwroot/images/weather/</c>, see its README): every code in MET's
/// legend resolves to a file that is there, every file there is reachable from a code, and none of them can
/// fetch anything or run a script.
/// </summary>
[Trait("Category", "SourceLint")]
public partial class WeatherSymbolImageTests
{
    private static readonly string Folder = Path.Combine(ClientSource.Root, "wwwroot", "images", "weather");

    private static IEnumerable<string> LegendCodes() =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "met-symbol-codes.txt"))
            .Where(line => line.Length > 0 && line[0] != '#');

    private static IEnumerable<string> SvgFiles() => Directory.EnumerateFiles(Folder, "*.svg");

    [Fact]
    public void Every_legend_code_resolves_to_its_own_vendored_file()
    {
        var problems = LegendCodes()
            .Select(code => (code, image: WeatherVisuals.SymbolOf(code)!.Image))
            .Where(c => c.image != $"{WeatherVisuals.SymbolImageFolder}{c.code}.svg"
                || !File.Exists(Path.Combine(ClientSource.Root, "wwwroot", c.image)))
            .Select(c => $"{c.code} → {c.image ?? "(no image)"}")
            .ToList();

        Assert.Empty(problems);
    }

    [Fact]
    public void Every_vendored_file_is_a_legend_code()
    {
        var codes = LegendCodes().ToHashSet(StringComparer.Ordinal);
        var stray = SvgFiles().Select(Path.GetFileNameWithoutExtension).Where(name => !codes.Contains(name!)).ToList();

        Assert.Empty(stray);
        Assert.Equal(codes.Count, SvgFiles().Count());
    }

    [Fact]
    public void The_licence_travels_with_the_files()
    {
        var licence = File.ReadAllText(Path.Combine(Folder, "LICENSE.txt"));
        Assert.Contains("The MIT License", licence, StringComparison.Ordinal);
        Assert.Contains("Copyright (c) 2015-2017 Yr", licence, StringComparison.Ordinal);
        Assert.Contains("MET Norway weather icons", File.ReadAllText(SourceTree.File("THIRD-PARTY-NOTICES.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void No_glyph_carries_a_script_or_an_external_reference()
    {
        var offenders = SvgFiles()
            .Where(file => Forbidden().IsMatch(File.ReadAllText(file)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Empty(offenders);
    }

    // A script, an event handler, embedded HTML, or any href / url() / @import that is not a same-document
    // fragment or an inline data: URI.
    [GeneratedRegex(@"<script|<foreignObject|\son[a-z]+\s*=|href\s*=\s*['""](?!#|data:)|url\(\s*['""]?(?!#|data:)|@import", RegexOptions.IgnoreCase)]
    private static partial Regex Forbidden();
}
