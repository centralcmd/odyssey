using Bunit;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>The words and rules every place that shows a file's details shares (issue #794).</summary>
public sealed class OdsFileDetailsTests : IAsyncDisposable
{
    private readonly BunitContext ctx = FileDetailsTestServices.NewContext();

    public ValueTask DisposeAsync() => ctx.DisposeAsync();

    private static readonly Guid IssuerId = Guid.Parse("54545454-0000-0000-0000-000000000001");
    private static readonly DateTime From = new(2026, 1, 1);
    private static readonly DateTime To = new(2026, 12, 31);
    private static readonly DateTime Issued = new(2026, 1, 12);

    private IRenderedComponent<OdsFileDetailsText> Render(DateTime? from, DateTime? to, DateTime? at, Guid? by) =>
        ctx.Render<OdsFileDetailsText>(p => p
            .Add(t => t.ValidFrom, from).Add(t => t.ValidTo, to).Add(t => t.IssuedAt, at).Add(t => t.IssuedBy, by)
            .Add(t => t.Contacts, [FileDetailsTestServices.Contact(IssuerId, "Gjensidige")]));

    [Fact]
    public void The_line_states_only_what_is_set()
    {
        static string Seen(IRenderedComponent<OdsFileDetailsText> cut) =>
            string.Concat(cut.Find(".odc-filedetails").ChildNodes
                .Where(n => n is not AngleSharp.Dom.IElement e || !e.ClassList.Contains("sr-only")).Select(n => n.TextContent)).Trim();

        Assert.Empty(Render(null, null, null, null).Markup.Trim());
        Assert.Equal("Valid Jan 1, 2026 – Dec 31, 2026 · Issued Jan 12, 2026 by Gjensidige", Seen(Render(From, To, Issued, IssuerId)));
        Assert.Equal("Valid from Jan 1, 2026", Seen(Render(From, null, null, null)));
        Assert.Equal("Valid until Dec 31, 2026", Seen(Render(null, To, null, null)));
        Assert.Equal("Issued Jan 12, 2026", Seen(Render(null, null, Issued, null)));
        Assert.Equal("Issued by Gjensidige", Seen(Render(null, null, null, IssuerId)));
    }

    [Fact]
    public void The_dash_of_a_period_is_read_in_words()
    {
        var cut = Render(From, To, null, null);

        Assert.Equal("Valid from Jan 1, 2026 to Dec 31, 2026", cut.Find(".sr-only").TextContent);
        Assert.Contains("–", cut.Find("[aria-hidden=true]").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(OdsContactsState.Withheld, "Contact hidden")]
    [InlineData(OdsContactsState.Failed, "Contact unavailable")]
    [InlineData(OdsContactsState.Ready, "Unknown contact")]
    public void An_issuer_that_cannot_be_named_says_why(OdsContactsState state, string expected) =>
        Assert.Equal(expected, OdsFileIssuer.Text(IssuerId, [], state));

    [Fact]
    public void An_archived_issuer_keeps_its_name_and_no_issuer_is_no_text()
    {
        var text = OdsFileIssuer.Text(IssuerId, [FileDetailsTestServices.Contact(IssuerId, "Old bank", archived: true)], OdsContactsState.Ready);

        Assert.Equal("Old bank (archived)", text);
        Assert.Null(OdsFileIssuer.Text(null, [], OdsContactsState.Withheld));
    }

    // ── The date rules ──────────────────────────────────────────────────────────

    [Fact]
    public void Dates_in_order_or_unset_are_fine()
    {
        Assert.Empty(OdsFileDateRules.Check(null, null, null));
        Assert.Empty(OdsFileDateRules.Check(From, From, Issued));
        Assert.Empty(OdsFileDateRules.Check(new DateTime(1000, 1, 1), new DateTime(9999, 12, 31), null));
    }

    /// <summary>A year the column can't hold is said on its own field, and hides the range message it would cause.</summary>
    [Fact]
    public void Each_date_in_error_has_its_own_message()
    {
        Assert.Equal(new Dictionary<OdsFileField, string> { [OdsFileField.ValidTo] = OdsFileDateRules.RangeError },
            OdsFileDateRules.Check(To, From, null));
        Assert.Equal([OdsFileField.ValidTo, OdsFileField.IssuedAt],
            OdsFileDateRules.Check(From, new DateTime(202, 1, 1), new DateTime(1, 1, 1)).Keys);
        Assert.Equal("Enter a year between 1000 and 9999.", OdsFileDateRules.YearError);
    }

    // ── Copies ──────────────────────────────────────────────────────────────────

    [Fact]
    public void An_update_reaches_every_copy_of_that_file_and_no_other()
    {
        var id = Guid.NewGuid();
        var updated = FileDetailsTestServices.Metadata(id, "new.pdf", FileType.Signed);
        updated.Description = "Final";
        updated.ValidTo = To;
        updated.IssuedBy = IssuerId;
        var copies = new[] { Copy(id), Copy(id), Copy(Guid.NewGuid()) };

        copies.Apply(updated);

        Assert.All(copies.Take(2), c =>
        {
            Assert.Equal(("new.pdf", "Final", FileType.Signed), (c.FileName, c.Description, c.FileType));
            Assert.Equal((To, IssuerId), (c.ValidTo, c.IssuedBy));
        });
        Assert.Equal("old.pdf", copies[2].FileName);

        static ExistingFileMetadata Copy(Guid id) => new()
        {
            Id = id,
            FileName = "old.pdf",
            ContentType = "application/pdf",
            SizeBytes = 1,
            UploadedAtUtc = DateTime.UtcNow,
        };
    }
}
