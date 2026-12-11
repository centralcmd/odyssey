using System.Text.RegularExpressions;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The location map's markup-free contract (issue #371 AC 5, 24; S1, S2). A location's name and a remote
/// style's attribution are untrusted text, and the map surface is where they would become markup. Every
/// node is built with createElement + textContent, and MapLibre's attribution control stays off, so the
/// style's own HTML attribution never reaches the DOM.
/// </summary>
public class LocationMapSourceLintTests
{
    private static readonly string[] Forbidden =
        ["setHTML", "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "MarkupString"];

    private static IReadOnlyList<string> ScanSet()
    {
        var files = new List<string> { Path.Combine(ClientSource.Root, "wwwroot", "js", "location-map.js") };
        files.AddRange(Directory.EnumerateFiles(Path.Combine(ClientSource.Root, "Components"), "OdsLocationMap.*"));
        // The station text's every stop on its way to the page (issue #659 AC 8): a Frost name is untrusted too.
        files.AddRange(StationFiles);
        return files;
    }

    private static readonly string[] StationFiles =
    [
        .. new[]
        {
            "WeatherStationFormat.cs",
            "WeatherStationList.razor",
            "WeatherHistoryChart.razor",
            "WeatherHistoryChart.razor.cs",
            "WeatherPointsPage.razor",
            "WeatherPointsPage.razor.cs",
        }.Select(f => Path.Combine(ClientSource.Root, "Pages", "Weather", f)),
    ];

    [Fact]
    public void The_station_files_are_in_the_scan_set()
    {
        Assert.All(StationFiles, f => Assert.True(File.Exists(f), $"{f} is missing"));
    }

    /// <summary>
    /// Issue #659 AC 8: no station field reaches a log. Station text has no business in a log template, a console
    /// line or an exception message in the files that handle it; a failure logs its class only.
    /// </summary>
    [Fact]
    public void No_station_text_is_logged()
    {
        var logCall = new Regex(@"(Log(Trace|Debug|Information|Warning|Error|Critical)\s*\(|console\.\w+\s*\()", RegexOptions.CultureInvariant);
        var stationField = new Regex(@"\b(Name|Municipality|Heading|PinName|Lines|heading|pinName|lines|name)\b", RegexOptions.CultureInvariant);
        var files = StationFiles.Append(Path.Combine(ClientSource.Root, "wwwroot", "js", "location-map.js"));
        var hits = files
            .SelectMany(file => File.ReadAllLines(file).Select((line, i) => (file, line, i)))
            .Where(x => !IsComment(x.line) && logCall.IsMatch(x.line) && stationField.IsMatch(x.line[logCall.Match(x.line).Index..]))
            .Select(x => $"{Path.GetFileName(x.file)}:{x.i + 1}")
            .ToList();

        Assert.True(hits.Count == 0, string.Join(Environment.NewLine, hits));
        Assert.DoesNotContain("console.", File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "js", "location-map.js")), StringComparison.Ordinal);
    }

    /// <summary>
    /// Issue #659 AC 4 (no JS runner in this project): opening a pin's popup first closes every OTHER popup without
    /// moving focus, then focuses its own Close button; Escape closes it and returns focus to its own pin.
    /// </summary>
    [Fact]
    public void One_popup_is_open_at_a_time_and_escape_returns_to_its_own_pin()
    {
        var module = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "js", "location-map.js"));
        var open = Regex.Match(module, @"m\.open = \(\) => \{(?<body>.*?)\n    \};", RegexOptions.Singleline);
        Assert.True(open.Success, "The per-pin open function is missing.");
        var body = open.Groups["body"].Value;
        var closeOthers = body.IndexOf("if (other !== m) other.close(false, false)", StringComparison.Ordinal);
        var focusClose = body.IndexOf("close.focus()", StringComparison.Ordinal);
        Assert.True(closeOthers >= 0 && focusClose > closeOthers, "Others must close (without focus) before Close is focused.");
        Assert.Matches(@"listen\(content, 'keydown', e => \{ if \(e\.key === 'Escape'\) \{[^}]*m\.close\(true\)", module);
        Assert.Matches(@"listen\(pin, 'keydown', e => \{ if \(e\.key === 'Escape' && popup\.isOpen\(\)\) \{[^}]*m\.close\(true\)", module);
        // Every pin is built through node(), so its strings land as text; a station's sit in <bdi>.
        Assert.Contains("node('bdi', {}, spec.heading)", module, StringComparison.Ordinal);
        Assert.Contains("node('bdi', {}, line)", module, StringComparison.Ordinal);
    }

    /// <summary>Issue #659 AC 16: the fitted view animates only without reduced motion — Re-centre and the re-fit both.</summary>
    [Fact]
    public void The_fitted_view_honours_reduced_motion()
    {
        var module = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "js", "location-map.js"));

        Assert.Contains("fit(h, motion ? 0 : 200)", module, StringComparison.Ordinal);
        Assert.Contains("fit(h, h.motion ? 0 : 200)", module, StringComparison.Ordinal);
        // The first view never animates, and no fit can zoom in past the start zoom.
        Assert.Contains("if (h.secondary.length) fit(h, 0);", module, StringComparison.Ordinal);
        Assert.Contains("maxZoom: h.startZoom", module, StringComparison.Ordinal);
    }

    /// <summary>Issue #659 §8.2: interop input is re-validated before any MapLibre call.</summary>
    [Fact]
    public void Markers_are_revalidated_in_js_before_use()
    {
        var module = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "js", "location-map.js"));

        Assert.Contains("placeSecondary(lib, h, validMarkers(options.markers, options.lat, options.lng));", module, StringComparison.Ordinal);
        Assert.Contains("placeSecondary(h.lib, h, validMarkers(markers, h.lngLat[1], h.lngLat[0]));", module, StringComparison.Ordinal);
        Assert.Contains("const MAX_MARKERS = 4;", module, StringComparison.Ordinal);
        Assert.Contains("Number.isFinite(lat) && Number.isFinite(lng)", module, StringComparison.Ordinal);
    }

    /// <summary>Issue #659 AC 5: the focused or open pin is raised above every other.</summary>
    [Fact]
    public void A_focused_or_open_pin_is_raised()
    {
        var css = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "css", "location-map.css"));

        Assert.Matches(@"\.loc-map-pin:focus-visible,\s*\.loc-map-pin\[aria-expanded=""true""\]\s*\{\s*z-index:\s*2;", css);
    }

    [Fact]
    public void The_scan_set_is_the_module_and_the_component()
    {
        var names = ScanSet().Where(File.Exists).Select(Path.GetFileName).ToList();

        Assert.Contains("location-map.js", names);
        Assert.Contains("OdsLocationMap.razor", names);
        Assert.Contains("OdsLocationMap.razor.cs", names);
    }

    [Fact]
    public void No_file_in_the_scan_set_builds_markup_from_a_string()
    {
        var hits = ScanSet()
            .SelectMany(file => File.ReadAllLines(file).Select((line, i) => (file, line, i)))
            .Where(x => !IsComment(x.line))
            .SelectMany(x => Forbidden.Where(f => x.line.Contains(f, StringComparison.Ordinal))
                .Select(f => $"{Path.GetFileName(x.file)}:{x.i + 1} uses {f}"))
            .ToList();

        Assert.True(hits.Count == 0, string.Join(Environment.NewLine, hits));
    }

    [Fact]
    public void The_attribution_control_is_only_ever_off()
    {
        var module = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "js", "location-map.js"));

        var settings = Regex.Matches(module, @"attributionControl\s*:\s*(?<value>[^,\s}]+)");
        Assert.NotEmpty(settings);
        Assert.All(settings, m => Assert.Equal("false", m.Groups["value"].Value));
        Assert.DoesNotContain("AttributionControl", module, StringComparison.Ordinal);
        Assert.DoesNotContain("customAttribution", module, StringComparison.Ordinal);
    }

    [Fact]
    public void Tile_requests_never_carry_credentials()
    {
        var module = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "js", "location-map.js"));

        Assert.Matches(@"transformRequest:\s*url\s*=>\s*\(\{\s*url,\s*credentials:\s*'omit'\s*\}\)", module);
    }

    // ── The self-hosted basemap's archive wiring (issue #384 §3.3, AC 8) ─────────────────────────────

    [Fact]
    public void The_basemap_archive_is_registered_verbatim_under_its_one_url()
    {
        var module = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "js", "location-map.js"));

        // Pre-registered under exactly this URL: an unregistered pmtiles:// URL makes the library build a
        // default source of its own, silently. 'same-origin' is inside FetchSource's declared type and sends
        // the session cookie to the deployment only, for nginx's auth_request.
        Assert.Contains("const protocol = new pmtiles.Protocol();", module, StringComparison.Ordinal);
        Assert.Contains(
            "protocol.add(new pmtiles.PMTiles(new pmtiles.FetchSource('/basemap/basemap.pmtiles', new Headers(), 'same-origin')));",
            module, StringComparison.Ordinal);
        Assert.Contains("lib.addProtocol('pmtiles', protocol.tile);", module, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(module, @"new\s+pmtiles\.FetchSource\("));
        Assert.Single(Regex.Matches(module, @"new\s+pmtiles\.PMTiles\("));
    }

    [Fact]
    public void Only_the_map_module_references_pmtiles()
    {
        var root = ClientSource.Root;
        var offenders = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".js", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal)
                || f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".html", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains(Path.Combine("wwwroot", "lib"), StringComparison.Ordinal))
            .Where(f => Path.GetFileName(f) != "location-map.js" && Path.GetFileName(f) != "service-worker.published.js")
            .Where(f => File.ReadAllText(f).Contains("pmtiles", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();

        Assert.True(offenders.Count == 0, "pmtiles referenced outside location-map.js: " + string.Join(", ", offenders));
    }

    private static bool IsComment(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.StartsWith("*", StringComparison.Ordinal)
            || trimmed.StartsWith("/*", StringComparison.Ordinal)
            || trimmed.StartsWith("@*", StringComparison.Ordinal);
    }
}
