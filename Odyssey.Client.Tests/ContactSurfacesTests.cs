using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Contacts;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The contact surfaces issue #48 changes outside the alias section itself, rendered (AC 37, 39, 41, 44 and
/// Non-Goal 2): the tile grid and its conditional tiles, the date fields' own error channels, the alias
/// dialog's focus move onto a splatted id, the bare section components, and the page's one live region with
/// its nonce. What still needs the rows of <c>ContactsPage</c> stays in <see cref="ContactAliasSurfaceTests"/>.
/// </summary>
public sealed class ContactSurfacesTests : IAsyncDisposable
{
    static ContactSurfacesTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private readonly BunitContext ctx = PageTestContext.Create(PermissionClaims.ContactsRead, PermissionClaims.ContactsUpdate);

    public async ValueTask DisposeAsync() => await ctx.DisposeAsync();

    private static ExistingContact Person(string? middleName = null, DateTime? dateOfDeath = null) => new()
    {
        ContactId = Guid.NewGuid(),
        ResolvedDisplayName = "Kari Nordmann",
        NormalizedName = "KARI NORDMANN",
        ExternalUid = "urn:uuid:person",
        Type = ContactType.Person,
        PersonDetails = new PersonDetailsDto
        {
            FirstName = "Kari",
            LastName = "Nordmann",
            MiddleName = middleName,
            DateOfDeath = dateOfDeath,
        },
    };

    private static ExistingContact Organization(DateTime? established = null, DateTime? dissolved = null) => new()
    {
        ContactId = Guid.NewGuid(),
        ResolvedDisplayName = "Pacific Home Insurance Co.",
        NormalizedName = "PACIFIC HOME INSURANCE CO.",
        ExternalUid = "urn:uuid:org",
        Type = ContactType.Organization,
        OrganizationDetails = new OrganizationDetailsDto
        {
            LegalName = "Pacific Home Insurance Co.",
            EstablishedDate = established,
            DissolvedDate = dissolved,
        },
    };

    private List<string> TileLabels(ExistingContact contact) =>
        ctx.Render<ContactInfoTiles>(p => p.Add(t => t.Contact, contact))
            .FindComponents<OdsInfoTile>().Select(t => t.Instance.Label ?? string.Empty).ToList();

    // ── The tiles (AC 39) ────────────────────────────────────────────────────

    /// <summary>
    /// Dense, because a Person card already rendered up to nine tiles against the grid's ceiling of eight and
    /// the middle name and date of death take it to eleven.
    /// </summary>
    [Fact]
    public void The_contact_tile_grid_is_dense()
    {
        var tiles = ctx.Render<ContactInfoTiles>(p => p.Add(t => t.Contact, Person()));

        Assert.Contains("dense", tiles.Find(".odc-tilegrid").ClassList);
    }

    /// <summary>No value renders no tile, per the grid's own rule.</summary>
    [Fact]
    public void The_middle_name_and_lifecycle_tiles_render_only_with_a_value()
    {
        var bare = TileLabels(Person());
        Assert.DoesNotContain("Middle name", bare);
        Assert.DoesNotContain("Date of death", bare);

        var full = TileLabels(Person(middleName: "Marie", dateOfDeath: new DateTime(2024, 3, 11)));
        Assert.Contains("Middle name", full);
        Assert.Contains("Date of death", full);

        var operating = TileLabels(Organization());
        Assert.DoesNotContain("Established", operating);
        Assert.DoesNotContain("Dissolved", operating);

        var historical = TileLabels(Organization(new DateTime(1974, 6, 1), new DateTime(2023, 6, 30)));
        Assert.Contains("Established", historical);
        Assert.Contains("Dissolved", historical);
    }

    [Fact]
    public void The_updated_caption_names_aliases()
    {
        var tiles = ctx.Render<ContactInfoTiles>(p => p.Add(t => t.Contact, Person()));

        Assert.Contains("bumped by any address, email, phone or alias change", tiles.Markup, StringComparison.Ordinal);
    }

    // ── The fields (birth/death pair, Non-Goal 2) ────────────────────────────

    /// <summary>
    /// The birth/death pair is checked from both sides, so each date needs its own Error / aria-invalid channel
    /// — which a bare <c>OdsDatePicker</c> lacks.
    /// </summary>
    [Theory]
    [InlineData(ContactType.Person, "dateOfBirth", "dateOfDeath")]
    [InlineData(ContactType.Organization, "establishedDate", "dissolvedDate")]
    public void Every_contact_date_field_carries_its_own_error(ContactType type, string first, string second)
    {
        var errors = new Dictionary<string, string> { [first] = $"{first} is wrong.", [second] = $"{second} is wrong." };
        var fields = ctx.Render<ContactFields>(p => p
            .Add(f => f.Draft, new ContactDraft { Type = type })
            .Add(f => f.FieldErrors, errors));

        var dates = fields.FindComponents<OdsDateField>();
        Assert.Equal(2, dates.Count);
        Assert.Equal([$"{first} is wrong.", $"{second} is wrong."], dates.Select(d => errors.Values.Single(v => d.Markup.Contains(v, StringComparison.Ordinal))));
        // OdsDatePicker applies the invalid state to its inner input through JS.
        Assert.All(dates, d =>
        {
            var id = d.Find("label").GetAttribute("for");
            Assert.Contains(ctx.JSInterop.Invocations, i => i.Identifier == "odsSetAttr"
                && Equals(i.Arguments[0], id) && Equals(i.Arguments[1], "aria-invalid") && Equals(i.Arguments[2], "true"));
        });
    }

    /// <summary>
    /// Aliases are added from the expanded card once the contact exists, so the create/edit field set never
    /// offers one and <c>NewContact</c> carries no alias member.
    /// </summary>
    [Theory]
    [InlineData(ContactType.Person)]
    [InlineData(ContactType.Organization)]
    public void The_contact_fields_do_not_edit_aliases(ContactType type)
    {
        var fields = ctx.Render<ContactFields>(p => p.Add(f => f.Draft, new ContactDraft { Type = type }));

        Assert.DoesNotContain("alias", fields.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.Null(typeof(NewContact).GetProperty("Aliases"));
    }

    // ── The alias dialog (AC 41) ─────────────────────────────────────────────

    /// <summary>
    /// <c>OdsField</c> has no typed <c>Id</c>: its unmatched-attribute splat carries the lowercase id through to
    /// the input, and a rejected alias moves focus there by that id.
    /// </summary>
    [Fact]
    public async Task A_rejected_alias_moves_focus_to_the_value_field_by_its_splatted_id()
    {
        Assert.Null(typeof(OdsField).GetProperty("Id"));
        Assert.Contains(typeof(OdsField).GetProperties(), p =>
            p.GetCustomAttribute<ParameterAttribute>()?.CaptureUnmatchedValues == true);

        var module = ctx.JSInterop.SetupModule("./js/profile-gate.js");
        module.Mode = JSRuntimeMode.Loose;
        var host = ctx.Render<MudDialogProvider>();
        var dialog = ctx.Render<ContactAliasDialog>(p => p
            .Add(d => d.Open, true)
            .Add(d => d.OnCommit, (_, _) => Task.FromResult<string?>("That alias is already on this contact.")));
        var input = host.WaitForElement(".odc-alias-form input");
        Assert.StartsWith("alias-value-", input.Id, StringComparison.Ordinal);

        input.Input("Kari");
        await host.InvokeAsync(() => host.FindAll("button").Single(b => b.TextContent.Contains("Create alias", StringComparison.Ordinal)).Click());

        host.WaitForAssertion(() => Assert.Contains("That alias is already on this contact.", host.Markup, StringComparison.Ordinal));
        var focus = Assert.Single(module.Invocations, i => i.Identifier == "focusById");
        Assert.Equal(input.Id, focus.Arguments[0]);
        Assert.NotNull(dialog);
    }

    // ── The bare sections and the page's live region (AC 37, 44) ─────────────

    /// <summary>Both section components render bare — the card owns the headings, so neither emits one.</summary>
    [Fact]
    public void The_alias_and_detail_sections_render_no_divider_of_their_own()
    {
        var contact = Person();
        var aliases = ctx.Render<ContactAliasSection>(p => p.Add(s => s.Contact, contact).Add(s => s.CanUpdate, true));
        var detail = ctx.Render<ContactDetailPanel>(p => p.Add(s => s.Contact, contact).Add(s => s.CanEdit, true));

        Assert.Empty(aliases.FindAll(".odc-sectiondivider"));
        Assert.Empty(detail.FindAll(".odc-sectiondivider"));
        Assert.Empty(aliases.FindComponents<OdsLiveAnnouncer>());
    }

    /// <summary>
    /// The page's one live region is aria-atomic and will not re-announce an identical string, so adding two
    /// aliases in succession must still produce two distinct messages.
    /// </summary>
    [Fact]
    public async Task The_page_has_one_live_region_and_an_identical_message_announces_twice()
    {
        ctx.UseInteractivity(false);
        var page = ctx.Render<ContactsPage>();

        Assert.Single(page.FindComponents<OdsLiveAnnouncer>());
        Assert.Equal("Search name, alias or notes…", page.Find(".ph-search input").GetAttribute("placeholder"));

        await page.InvokeAsync(() => ComponentState.Invoke(page.Instance, "Announce", "Alias added"));
        var first = page.FindComponent<OdsLiveAnnouncer>().Instance.Message;
        await page.InvokeAsync(() => ComponentState.Invoke(page.Instance, "Announce", "Alias added"));
        var second = page.FindComponent<OdsLiveAnnouncer>().Instance.Message;

        Assert.NotEqual(first, second);
        Assert.Equal("Alias added", first!.Trim('\u200B'));
        Assert.Equal("Alias added", second!.Trim('\u200B'));
    }
}
