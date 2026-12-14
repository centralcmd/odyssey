using Odyssey.Client.Components;
using Odyssey.Client.Pages.Contacts;
using Odyssey.Dtos;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The contact picker's lifecycle suffix (issue #48 AC 38): a deceased person or a dissolved organization
/// carries its marker in the option label, which puts it in the accessible name, and stays selectable.
/// </summary>
public class ContactAliasOptionTests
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
}
