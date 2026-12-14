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
    // ── The picker suffix (AC 38) ─────────────────────────────────────────────

    // ── The card, the fields and the copy ─────────────────────────────────────

    // AC 37: the divider is emitted by ContactsPage's Sections slot. The card's rows arrive through
    // OdsInfiniteList, which materialises nothing without the JS observer bUnit has no real
    // implementation of, so this half stays a source check (the same reason ContractsPageRowActionTests
    // gives). That both section components render bare is rendered in ContactSurfacesTests.
    [Fact]
    public void The_aliases_divider_is_emitted_by_the_card()
    {
        var card = ReadClient("Pages/Contacts/ContactsPage.razor");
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
            "Pages/Contacts/ContactAliasSection.razor",
            "Pages/Contacts/ContactAliasSection.razor.cs",
            "Pages/Contacts/ContactAliasDialog.razor",
            "Pages/Contacts/ContactAliasText.cs",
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
