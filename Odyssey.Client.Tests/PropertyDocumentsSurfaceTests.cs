using System.Reflection;
using System.Text.RegularExpressions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Moq;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The smaller pieces of the property Documents feature (issue #210): the name → type guess, the delete dialog's document line and the
/// Properties row menu's "Attach documents" gate.
/// </summary>
[Trait("Category", "SourceLint")]
public class PropertyDocumentsSurfaceTests
{
    static PropertyDocumentsSurfaceTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    // ── PropertyFileTypeGuess ───────────────────────────────────────────────────

    [Theory]
    [InlineData("skjøte-storgata-14.pdf", FileType.Deed)]
    [InlineData("Grunnbok utskrift.pdf", FileType.Deed)]
    [InlineData("DEED.PDF", FileType.Deed)]
    [InlineData("Kjøpekontrakt signert.pdf", FileType.PurchaseAgreement)]
    [InlineData("purchase-agreement.pdf", FileType.PurchaseAgreement)]
    [InlineData("takst-2025.pdf", FileType.Valuation)]
    [InlineData("Appraisal.pdf", FileType.Valuation)]
    [InlineData("EU-kontroll 2025.pdf", FileType.Inspection)]
    [InlineData("tilstandsrapport.pdf", FileType.Inspection)]
    [InlineData("vognkort.jpg", FileType.Registration)]
    [InlineData("forsikringsbevis.pdf", FileType.InsurancePolicy)]
    [InlineData("garantibevis.pdf", FileType.Warranty)]
    [InlineData("faktura-rørlegger.pdf", FileType.Receipt)]
    [InlineData("repair-log.pdf", FileType.Maintenance)]
    [InlineData("skattemelding.pdf", FileType.Tax)]
    [InlineData("tegning-1-etasje.png", FileType.Drawing)]
    public void A_recognisable_name_guesses_its_type(string fileName, FileType expected) =>
        Assert.Equal(expected, PropertyFileTypeGuess.Guess(fileName));

    /// <summary>
    /// An unmatched name falls to Other — never to Deed, the first member in reading order. A default
    /// of Deed would quietly assert that an arbitrary scan is the title document.
    /// </summary>
    [Theory]
    [InlineData("scan001.pdf")]
    [InlineData("IMG_4411.jpeg")]
    [InlineData("")]
    public void An_unmatched_name_guesses_Other_never_Deed(string fileName)
    {
        Assert.Equal(FileType.Other, PropertyFileTypeGuess.Guess(fileName));
        Assert.Equal("Other", PropertyFileTypeGuess.GuessKey(fileName));
    }

    /// <summary>The first matching rule wins, in the design system's order.</summary>
    [Fact]
    public void The_first_matching_rule_wins() =>
        Assert.Equal(FileType.Deed, PropertyFileTypeGuess.Guess("title-insurance-invoice.pdf"));

    [Fact]
    public void Every_guessed_key_is_a_registry_key()
    {
        var keys = OdsTypeRegistries.FileTypes.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var name in new[] { "deed", "sale", "takst", "survey", "regist", "policy", "garanti", "invoice", "maint", "tax", "plan", "x" })
        {
            Assert.Contains(PropertyFileTypeGuess.GuessKey(name), keys);
        }
    }

    /// <summary>
    /// The guess mirrors the design system's <c>propGuessFileType</c> rule for rule. The DS patterns
    /// are read from <c>properties-data.js</c> and evaluated the way the DS evaluates them (first match
    /// over the lower-cased name); every alternative word in every rule, plus a mixed corpus, must
    /// guess the same on both sides — so a rule added, dropped or reordered on one side fails here.
    /// </summary>
    [SkippableFact]
    public void The_guess_agrees_with_the_design_systems_rule()
    {
        var path = DesignSystemSource.File(Path.Combine("ui_kits", "web", "properties-data.js"));

        var source = File.ReadAllText(path);
        var body = source[source.IndexOf("propGuessFileType", StringComparison.Ordinal)..];
        var rules = Regex.Matches(body[..body.IndexOf("rules.find", StringComparison.Ordinal)],
                @"\[/(?<re>[^/]+)/,\s*'(?<key>\w+)'\]")
            .Select(m => (Pattern: new Regex(m.Groups["re"].Value), Key: m.Groups["key"].Value))
            .ToList();

        Assert.Equal(11, rules.Count);

        string DsGuess(string name) =>
            rules.FirstOrDefault(r => r.Pattern.IsMatch(name.ToLowerInvariant())).Key ?? "Other";

        var corpus = rules
            .SelectMany(r => r.Pattern.ToString().Split('|'))
            .SelectMany(word => new[] { word, word.ToUpperInvariant(), $"2025-{word}-scan.pdf" })
            .Concat(["scan001.pdf", "IMG_4411.jpeg", "title-insurance-invoice.pdf", "Kjøpekontrakt.PDF"]);

        foreach (var name in corpus)
        {
            Assert.True(DsGuess(name) == PropertyFileTypeGuess.GuessKey(name),
                $"'{name}': design system guesses {DsGuess(name)}, the client {PropertyFileTypeGuess.GuessKey(name)}");
        }
    }

    // ── DeletePropertyDialog's document line ────────────────────────────────────

    /// <summary>
    /// There is no count on ExistingProperty (Non-Goal 4), so a property never opened says its links go
    /// without a number — never "No documents", which would be a claim the client cannot back.
    /// </summary>
    [Theory]
    [InlineData(null, "Its document links, if it has any — the files stay in Files")]
    [InlineData(0, "No documents")]
    [InlineData(1, "1 document link — the file stays in Files")]
    [InlineData(3, "3 document links — the files stay in Files")]
    public async Task The_delete_dialog_states_what_happens_to_the_documents(int? count, string expected)
    {
        await using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        // The dialog reads the property's contract links (issue #208); it never calls here without
        // contracts.read, which this host does not grant.
        ctx.Services.AddSingleton(new Mock<IPropertiesApiClient>().Object);

        var cut = ctx.Render<DeleteHost>(p => p.Add(h => h.DocumentCount, count));

        var line = cut.FindAll(".prop-del-list li")
            .Single(li => li.TextContent.Contains("attach_file", StringComparison.Ordinal));
        Assert.Equal(expected, line.TextContent.Replace("attach_file", string.Empty, StringComparison.Ordinal).Trim());
    }

    public sealed class DeleteHost : ComponentBase
    {
        [Parameter] public int? DocumentCount { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<DeletePropertyDialog>(1);
            builder.AddComponentParameter(2, nameof(DeletePropertyDialog.Property), new ExistingProperty
            {
                PropertyId = Guid.NewGuid(),
                Name = "Storgata 14",
                Description = "Primary residence",
                Type = PropertyType.RealEstate,
                CurrencyCode = "NOK",
            });
            builder.AddComponentParameter(3, nameof(DeletePropertyDialog.Open), true);
            builder.AddComponentParameter(4, nameof(DeletePropertyDialog.DocumentCount), DocumentCount);
            builder.CloseComponent();
        }
    }

    // ── PropertiesPage's row menu ───────────────────────────────────────────────

    // PropertiesPage is an @page whose permissions are read only in the browser, so the menu builder is
    // driven directly over a constructed instance with its claim flags set — the branch itself, not a
    // lint of its text.
    private static PropertiesPage CardWith(bool update, bool filesRead)
    {
        var card = new PropertiesPage();
        SetField(card, "_canUpdate", update);
        SetField(card, "_canReadFiles", filesRead);
        return card;
    }

    private static void SetField(object target, string name, object value) =>
        typeof(PropertiesPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static T Call<T>(PropertiesPage card, string method, params object[] args) =>
        (T)typeof(PropertiesPage).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(card, args)!;

    private static readonly ExistingProperty Row = new()
    {
        PropertyId = Guid.Parse("21021021-0000-0000-0000-000000000003"),
        Name = "Storgata 14",
        Description = "Primary residence",
        Type = PropertyType.RealEstate,
        CurrencyCode = "NOK",
    };

    /// <summary>POST …/files needs properties.update AND files.read (§7.2) — either alone offers nothing.</summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void Attach_documents_needs_both_properties_update_and_files_read(bool update, bool filesRead, bool offered)
    {
        var items = Call<IReadOnlyList<OdsMenuItem>>(CardWith(update, filesRead), "RowActions", Row);

        var attach = items.Where(i => i.Label == "Attach documents").ToList();
        Assert.Equal(offered ? 1 : 0, attach.Count);
        if (offered)
        {
            Assert.Equal("attach_file", attach[0].Icon);
        }
    }

    /// <summary>The menu item expands the row and issues a fresh token for that property alone.</summary>
    [Fact]
    public void Attach_documents_expands_the_row_and_issues_a_fresh_token()
    {
        var card = CardWith(update: true, filesRead: true);
        var other = Guid.NewGuid();

        Assert.Null(Call<Guid?>(card, "AttachTokenFor", Row.PropertyId));

        Call<object?>(card, "AttachDocuments", Row.PropertyId);
        var first = Call<Guid?>(card, "AttachTokenFor", Row.PropertyId);
        Call<object?>(card, "AttachDocuments", Row.PropertyId);
        var second = Call<Guid?>(card, "AttachTokenFor", Row.PropertyId);

        Assert.True(Call<bool>(card, "IsExpanded", Row.PropertyId));
        Assert.NotNull(first);
        Assert.NotEqual(Guid.Empty, first);
        Assert.NotEqual(first, second);
        Assert.Null(Call<Guid?>(card, "AttachTokenFor", other));
    }

    /// <summary>
    /// Collapsing or switching the open card consumes a pending request: the section is created afresh on
    /// every expand and cannot remember a token it already handled, so a kept token would reopen the
    /// dialog on every re-expand.
    /// </summary>
    [Fact]
    public void Collapsing_the_card_consumes_the_pending_attach_and_estimate_requests()
    {
        var card = CardWith(update: true, filesRead: true);
        Call<object?>(card, "AttachDocuments", Row.PropertyId);
        Call<object?>(card, "NewEstimate", Row.PropertyId);

        Call<object?>(card, "ToggleExpand", Row.PropertyId);
        Call<object?>(card, "ToggleExpand", Row.PropertyId);

        Assert.True(Call<bool>(card, "IsExpanded", Row.PropertyId));
        Assert.Null(Call<Guid?>(card, "AttachTokenFor", Row.PropertyId));
        Assert.Null(Call<Guid?>(card, "NewEstimateTokenFor", Row.PropertyId));
    }

    /// <summary>
    /// The delete dialog gets the count the section last reported, and nothing — not zero — for a
    /// property whose section never loaded.
    /// </summary>
    [Fact]
    public void The_card_hands_the_delete_dialog_the_last_reported_count_or_none()
    {
        var card = CardWith(update: true, filesRead: true);

        Assert.Null(Call<int?>(card, "DocumentCountFor", Row.PropertyId));

        Call<object?>(card, "OnDocumentCountChanged", Row.PropertyId, 0);
        Assert.Equal(0, Call<int?>(card, "DocumentCountFor", Row.PropertyId));

        Call<object?>(card, "OnDocumentCountChanged", Row.PropertyId, 4);
        Assert.Equal(4, Call<int?>(card, "DocumentCountFor", Row.PropertyId));
    }
}
