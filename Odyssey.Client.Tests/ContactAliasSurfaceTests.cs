using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos;
using Odyssey.Dtos.Journal;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The contact surfaces issue #48 changes outside the alias section itself: the picker's lifecycle
/// suffix (AC 38), and the two checks that stay source lints — the card's divider (its rows need a JS
/// observer bUnit lacks) and the no-literal alias cap. The tiles, the date fields, the alias dialog's focus,
/// the bare sections and the announcer's nonce are rendered in <see cref="ContactSurfacesTests"/>.
/// </summary>
[Trait("Category", "SourceLint")]
public class ContactAliasSurfaceTests
{
    private static ExistingContact Person(DateTime? dateOfDeath = null, string? middleName = null) => new()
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

    private static ExistingContact Organization(DateTime? dissolved = null, DateTime? established = null) => new()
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

    // ── The picker suffix (AC 38) ─────────────────────────────────────────────

    // It goes into the option's LABEL, not a sub-line. That puts it in the accessible name by
    // construction — and OdsCombobox renders no OdsOption.Sub at all (only OdsTagMultiSelect does),
    // so a sub-line would have been silently invisible.
    [Fact]
    public void A_deceased_contact_carries_its_marker_in_the_option_label()
    {
        var option = OdsContactOptions.From(Person(new DateTime(2024, 3, 11)));

        Assert.Equal("Kari Nordmann · Deceased", option.Label);
        Assert.Null(option.Sub);
    }

    [Fact]
    public void A_dissolved_organization_carries_its_marker_in_the_option_label()
    {
        var option = OdsContactOptions.From(Organization(dissolved: new DateTime(2023, 6, 30)));

        Assert.Equal("Pacific Home Insurance Co. · Dissolved", option.Label);
    }

    // An operating company needs no badge, so an establishment date alone adds nothing.
    [Fact]
    public void An_established_only_organization_gets_no_suffix()
    {
        var option = OdsContactOptions.From(Organization(established: new DateTime(1974, 6, 1)));

        Assert.Equal("Pacific Home Insurance Co.", option.Label);
    }

    [Fact]
    public void A_living_contact_gets_no_suffix()
    {
        Assert.Equal("Kari Nordmann", OdsContactOptions.From(Person()).Label);
    }

    // The contact stays SELECTABLE: recording either date removes no capability, so a deceased
    // person is still offered by the active-contacts projection.
    [Fact]
    public void A_deceased_contact_is_still_offered_by_the_picker()
    {
        var deceased = Person(new DateTime(2024, 3, 11));

        var options = OdsContactOptions.Active([deceased]);

        var option = Assert.Single(options);
        Assert.Equal(deceased.ContactId.ToString(), option.Value);
        Assert.Contains("Deceased", option.Label, StringComparison.Ordinal);
    }

    // The narrow finance embed carries no Type, deliberately, so its option falls back rather than
    // the embed being widened to supply a glyph.
    [Fact]
    public void A_contact_embed_still_yields_a_usable_option()
    {
        var embed = new ContactEmbed { ContactId = Guid.NewGuid(), ResolvedDisplayName = "Kari Nordmann" };

        var option = OdsContactOptions.From(embed);

        Assert.Equal(embed.ContactId.ToString(), option.Value);
        Assert.Equal("Kari Nordmann", option.Label);
    }

    // ── The card, the fields and the copy ─────────────────────────────────────

    // AC 37: the divider is emitted by ContactsCard's Sections slot. The card's rows arrive through
    // OdsInfiniteList, which materialises nothing without the JS observer bUnit has no real
    // implementation of, so this half stays a source check (the same reason ContractsCardRowActionTests
    // gives). That both section components render bare is rendered in ContactSurfacesTests.
    [Fact]
    public void The_aliases_divider_is_emitted_by_the_card()
    {
        var card = ReadClient("Pages/Finance/ContactsCard.razor");
        Assert.Contains("<OdsSectionDivider Label=\"Aliases\"", card, StringComparison.Ordinal);
        Assert.Contains("<ContactAliasSection", card, StringComparison.Ordinal);
    }

    // The cap is shared from Odyssey.Dtos, which both halves of the stack reference — so there is one
    // number and no client-side literal to drift from the server's.
    [Fact]
    public void The_client_holds_no_literal_copy_of_the_alias_cap()
    {
        Assert.Equal(32, ContactAliasRules.MaxPerContact);

        foreach (var file in new[]
        {
            "Pages/Finance/ContactAliasSection.razor",
            "Pages/Finance/ContactAliasSection.razor.cs",
            "Pages/Finance/ContactAliasDialog.razor",
            "Pages/Finance/ContactAliasText.cs",
        })
        {
            foreach (var line in CodeLines(ReadClient(file)))
            {
                Assert.DoesNotContain("32", line, StringComparison.Ordinal);
                Assert.DoesNotContain("128", line, StringComparison.Ordinal);
                Assert.DoesNotContain("64", line, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// The lines of a source file that are actual CODE — comments dropped. A lint asserting the
    /// absence of a literal has to ignore prose, or the very comment explaining why the literal is
    /// forbidden fails it.
    /// </summary>
    private static IEnumerable<string> CodeLines(string source) =>
        SourceLint.StripComments(source).Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0);

    /// <summary>Reads a checked-in client source file by its project-relative path.</summary>
    private static string ReadClient(string relativePath) =>
        File.ReadAllText(Path.Combine(ClientSource.Root, relativePath));
}
