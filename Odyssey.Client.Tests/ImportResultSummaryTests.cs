using Bunit;
using Microsoft.AspNetCore.Components;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// <see cref="ImportResultSummary"/> and <see cref="ImportSkipGroup"/> (issue #718 DU-11): the result tiles and the
/// grouped skipped list the calendar, journal, task and contact import dialogs share. The markup is pinned element by
/// element because the dialogs moved onto it without a visual change.
/// </summary>
public class ImportResultSummaryTests
{
    private static readonly IReadOnlyList<ImportResultSummary.Group> TwoGroups =
    [
        new("No date", 3, ["Trip", " "]),
        new("Bad", 1, ["Broken"]),
    ];

    private static IRenderedComponent<ImportResultSummary> Render(
        BunitContext ctx, int skipped, int removed = 0, HashSet<string>? open = null, List<string>? toggled = null,
        string prefix = "cal-imp", RenderFragment? lines = null) =>
        ctx.Render<ImportResultSummary>(p => p
            .Add(s => s.Prefix, prefix)
            .Add(s => s.AddedIcon, "note_add")
            .Add(s => s.AddedCount, 4)
            .Add(s => s.UpdatedCount, 2)
            .Add(s => s.SkippedCount, skipped)
            .Add(s => s.RemovedCount, removed)
            .Add(s => s.SkipsHeading, "Skipped entries, by reason")
            .Add(s => s.SkipGroups, TwoGroups)
            .Add(s => s.SampleIcon, "menu_book")
            .Add(s => s.SampleText, t => string.IsNullOrWhiteSpace(t) ? "Untitled entry" : t)
            .Add(s => s.CleanText, "Every entry in the file imported cleanly.")
            .Add(s => s.OpenReasons, open ?? [])
            .Add(s => s.OnToggle, (string reason) => toggled?.Add(reason))
            .Add(s => s.ChildContent, lines ?? (b => b.AddMarkupContent(0, "<p class=\"between\">lines</p>"))));

    [Fact]
    public void The_tiles_show_the_counts_with_the_prefix_classes()
    {
        using var ctx = new BunitContext();
        var cut = Render(ctx, skipped: 4);

        var stats = cut.Find(".cal-imp-stats");
        Assert.Equal("cal-imp-stats", stats.ClassName);
        var tiles = stats.Children;
        Assert.Equal(3, tiles.Length);
        Assert.Equal("cal-imp-stat ok", tiles[0].ClassName);
        Assert.Equal("note_add", tiles[0].QuerySelector(".material-icons")!.TextContent);
        Assert.Equal("4", tiles[0].QuerySelector(".cal-imp-stat-n")!.TextContent);
        Assert.Equal("imported", tiles[0].QuerySelector(".cal-imp-stat-l")!.TextContent);
        Assert.Equal("cal-imp-stat upd", tiles[1].ClassName);
        Assert.Equal("sync", tiles[1].QuerySelector(".material-icons")!.TextContent);
        Assert.Equal("2", tiles[1].QuerySelector(".cal-imp-stat-n")!.TextContent);
        Assert.Equal("cal-imp-stat skip", tiles[2].ClassName);
        Assert.Equal("rule", tiles[2].QuerySelector(".material-icons")!.TextContent);
        Assert.Equal("4", tiles[2].QuerySelector(".cal-imp-stat-n")!.TextContent);
        Assert.Equal("skipped", tiles[2].QuerySelector(".cal-imp-stat-l")!.TextContent);
        Assert.All(stats.QuerySelectorAll(".material-icons"), i => Assert.Equal("true", i.GetAttribute("aria-hidden")));
    }

    [Fact]
    public void A_removed_count_adds_the_fourth_tile_and_the_four_column_grid()
    {
        using var ctx = new BunitContext();
        var cut = Render(ctx, skipped: 0, removed: 2);

        var stats = cut.Find(".cal-imp-stats");
        Assert.Equal("cal-imp-stats cal-imp-stats--four", stats.ClassName);
        var removed = stats.Children[3];
        Assert.Equal("cal-imp-stat rm", removed.ClassName);
        Assert.Equal("delete_sweep", removed.QuerySelector(".material-icons")!.TextContent);
        Assert.Equal("2", removed.QuerySelector(".cal-imp-stat-n")!.TextContent);
        Assert.Equal("removed", removed.QuerySelector(".cal-imp-stat-l")!.TextContent);
    }

    [Fact]
    public void Nothing_skipped_shows_the_clean_line_and_no_list()
    {
        using var ctx = new BunitContext();
        var cut = Render(ctx, skipped: 0);

        Assert.Equal("cal-imp-stat", cut.FindAll(".cal-imp-stat")[2].ClassName);
        Assert.Equal("check_circle", cut.FindAll(".cal-imp-stat")[2].QuerySelector(".material-icons")!.TextContent);
        Assert.Empty(cut.FindAll(".cal-imp-skips"));
        var clean = cut.Find(".cal-imp-clean");
        Assert.Equal("task_alt", clean.QuerySelector(".material-icons")!.TextContent);
        Assert.Equal("task_altEvery entry in the file imported cleanly.", clean.TextContent.Trim());
    }

    [Fact]
    public void The_dialog_lines_sit_between_the_tiles_and_the_skipped_list()
    {
        using var ctx = new BunitContext();
        var cut = Render(ctx, skipped: 4);

        var order = cut.Nodes.OfType<AngleSharp.Dom.IElement>().Select(e => e.ClassName).ToList();
        Assert.Equal(["cal-imp-stats", "between", "cal-imp-skips"], order);
    }

    [Fact]
    public void Each_group_is_a_collapsed_toggle_until_the_dialog_opens_it()
    {
        using var ctx = new BunitContext();
        var toggled = new List<string>();
        var cut = Render(ctx, skipped: 4, toggled: toggled);

        Assert.Equal("Skipped entries, by reason", cut.Find(".cal-imp-skips-head").TextContent);
        var groups = cut.FindAll(".cal-imp-skip");
        Assert.Equal(2, groups.Count);
        Assert.All(groups, g => Assert.Equal("cal-imp-skip", g.ClassName));
        var head = cut.Find(".cal-imp-skip-head");
        Assert.Equal("button", head.GetAttribute("type"));
        Assert.Equal("false", head.GetAttribute("aria-expanded"));
        Assert.Equal("material-icons cal-imp-skip-chev", head.Children[0].ClassName);
        Assert.Equal("No date", head.QuerySelector(".cal-imp-skip-reason")!.TextContent);
        Assert.Equal("3", head.QuerySelector(".cal-imp-skip-count")!.TextContent);
        Assert.Empty(cut.FindAll(".cal-imp-skip-list"));

        cut.FindAll(".cal-imp-skip-head")[1].Click();

        Assert.Equal(["Bad"], toggled);
    }

    [Fact]
    public void An_open_group_lists_its_samples_with_the_untitled_fallback_and_the_rest_as_more()
    {
        using var ctx = new BunitContext();
        var cut = Render(ctx, skipped: 4, open: ["No date"]);

        var group = cut.Find(".cal-imp-skip.open");
        Assert.Equal("cal-imp-skip open", group.ClassName);
        Assert.Equal("true", group.QuerySelector(".cal-imp-skip-head")!.GetAttribute("aria-expanded"));
        var items = group.QuerySelectorAll(".cal-imp-skip-list > li");
        Assert.Equal(3, items.Length);
        Assert.Equal("cal-imp-skip-item", items[0].ClassName);
        Assert.Equal("menu_book", items[0].QuerySelector(".material-icons")!.TextContent);
        Assert.Equal("Trip", items[0].Children[1].TextContent);
        Assert.Equal("Untitled entry", items[1].Children[1].TextContent);
        Assert.Equal("cal-imp-skip-more", items[2].ClassName);
        Assert.Equal("+1 more", items[2].TextContent);
        Assert.Single(cut.FindAll(".cal-imp-skip-list"));
    }

    [Fact]
    public void The_contact_prefix_styles_every_element_as_the_contact_dialog()
    {
        using var ctx = new BunitContext();
        var cut = Render(ctx, skipped: 4, open: ["Bad"], prefix: "cp-imp");

        Assert.Empty(cut.FindAll("[class*=cal-imp]"));
        foreach (var selector in new[]
                 {
                     ".cp-imp-stats", ".cp-imp-stat.ok", ".cp-imp-stat-body", ".cp-imp-stat-n", ".cp-imp-stat-l",
                     ".cp-imp-skips", ".cp-imp-skips-head", ".cp-imp-skip.open", ".cp-imp-skip-head", ".cp-imp-skip-chev",
                     ".cp-imp-skip-reason", ".cp-imp-skip-count", ".cp-imp-skip-list", ".cp-imp-skip-item",
                 })
        {
            Assert.NotEmpty(cut.FindAll(selector));
        }
    }

    [Fact]
    public void A_standalone_group_carries_its_tone()
    {
        using var ctx = new BunitContext();
        var toggles = 0;
        var cut = ctx.Render<ImportSkipGroup>(p => p
            .Add(g => g.Prefix, "cal-imp")
            .Add(g => g.Tone, "rm")
            .Add(g => g.Icon, "delete_sweep")
            .Add(g => g.Label, "Events removed from Personal")
            .Add(g => g.Count, 5)
            .Add(g => g.SampleTitles, ["One", "Two"])
            .Add(g => g.SampleText, t => t ?? "")
            .Add(g => g.Open, true)
            .Add(g => g.OnToggle, () => toggles++));

        Assert.Equal("cal-imp-skip open rm", cut.Find("div").ClassName);
        Assert.Equal("+3 more", cut.Find(".cal-imp-skip-more").TextContent);
        cut.Find("button").Click();
        Assert.Equal(1, toggles);
    }
}
