using Microsoft.AspNetCore.Components;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Internet;
using Odyssey.Dtos.Journal;
using System.Net;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The staged-create flow behind every inline "Add ‹name›" row — <see cref="ContactQuickCreate"/> and
/// <see cref="TagQuickCreate{TTag}"/>.
/// </summary>
/// <remarks>
/// <para>
/// A picker's create callback has to hand back the option to select in the same gesture, so it cannot
/// await: the option carries a temporary GUID and the POST runs behind it. Every host then awaits
/// <c>WhenSettledAsync</c> and maps its ids through <c>Resolve</c> before submitting.
/// </para>
/// <para>
/// The rule that matters most is the failure one. A create the server rejected must resolve to
/// <c>null</c>, never to the temporary id — posting one would send an id no server row backs, and on
/// the transaction form it would sink the whole save with it. That is invisible on the happy path,
/// which is exactly why it is pinned here rather than left to the hosts' own tests.
/// </para>
/// </remarks>
public class QuickCreateServiceTests
{
    private static readonly Uri Created = new("http://localhost/api/contacts/3f7c1a92-1111-4c2b-9f4e-0d1a2b3c4d5e");
    private static readonly Guid CreatedId = Guid.Parse("3f7c1a92-1111-4c2b-9f4e-0d1a2b3c4d5e");

    private static ApiResult Ok() => ApiResult.Success(HttpStatusCode.Created, Created);

    private static ApiResult Fail(HttpStatusCode status, string detail) =>
        ApiResult.Failure(status, new ApiProblem { Status = (int)status, Detail = detail });

    // The toast is a side effect these tests don't assert on; a stub keeps them off MudBlazor's
    // service graph, which a plain unit test has no reason to stand up.
    private static ISnackbar Snackbar() => Mock.Of<ISnackbar>();

    // ── ContactQuickCreate ───────────────────────────────────────────────────

    private static (ContactQuickCreate Creator, Mock<IContactsApiClient> Api, Mock<IReferenceDataCache> Cache)
        ContactCreator(Func<NewContact, ApiResult> respond)
    {
        var api = new Mock<IContactsApiClient>();
        api.Setup(a => a.CreateAsync(It.IsAny<NewContact>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((NewContact c, CancellationToken _) => respond(c));

        var cache = new Mock<IReferenceDataCache>();
        return (new ContactQuickCreate(api.Object, cache.Object, Snackbar()), api, cache);
    }

    [Fact]
    public async Task A_staged_contact_resolves_to_the_id_the_server_issued()
    {
        var (creator, _, cache) = ContactCreator(_ => Ok());

        var option = creator.Begin("Kiwi Minipris", nameof(ContactType.Organization));
        await creator.WhenSettledAsync();

        Assert.NotNull(option);
        Assert.Equal("Kiwi Minipris", option.Label);
        Assert.Equal(CreatedId.ToString(), creator.Resolve(option.Value));

        // The session-wide contact cache now holds a list without the new record.
        cache.Verify(c => c.InvalidateContacts(), Times.Once);
    }

    /// <summary>
    /// The rule the whole shape exists for: a rejected create resolves to null, so the host drops the
    /// link instead of posting an id the server never issued.
    /// </summary>
    [Fact]
    public async Task A_rejected_contact_resolves_to_null_and_reports_its_temporary_id()
    {
        string? failed = null;
        var (creator, _, _) = ContactCreator(_ => Fail(HttpStatusCode.BadRequest, "nope"));
        creator.OnCreateFailed = id => failed = id;

        var option = creator.Begin("Kiwi Minipris", nameof(ContactType.Organization))!;
        await creator.WhenSettledAsync();

        Assert.Null(creator.Resolve(option.Value));
        Assert.Equal(option.Value, failed);
    }

    /// <summary>A thrown request is the same outcome as a rejected one — never a resolved id.</summary>
    [Fact]
    public async Task A_thrown_request_resolves_to_null()
    {
        var api = new Mock<IContactsApiClient>();
        api.Setup(a => a.CreateAsync(It.IsAny<NewContact>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("offline"));
        var creator = new ContactQuickCreate(api.Object, Mock.Of<IReferenceDataCache>(), Snackbar());

        var option = creator.Begin("Kiwi", nameof(ContactType.Organization))!;
        await creator.WhenSettledAsync();

        Assert.Null(creator.Resolve(option.Value));
    }

    /// <summary>
    /// A 201 with no Location header leaves nothing to resolve to. Null is the honest answer — the
    /// contact exists, but this form cannot name it, and guessing would post a fabricated id.
    /// </summary>
    [Fact]
    public async Task A_create_with_no_location_header_resolves_to_null()
    {
        var (creator, _, _) = ContactCreator(_ => ApiResult.Success(HttpStatusCode.Created));

        var option = creator.Begin("Kiwi", nameof(ContactType.Organization))!;
        await creator.WhenSettledAsync();

        Assert.Null(creator.Resolve(option.Value));
    }

    /// <summary>An id this creator never staged passes straight through — it is already a real one.</summary>
    [Fact]
    public void An_id_that_was_never_staged_passes_through_unchanged()
    {
        var (creator, _, _) = ContactCreator(_ => Ok());
        var real = Guid.NewGuid().ToString();

        Assert.Equal(real, creator.Resolve(real));
        Assert.Null(creator.Resolve(null));
        Assert.Null(creator.Resolve(string.Empty));
    }

    [Fact]
    public void A_blank_name_stages_nothing()
    {
        var (creator, api, _) = ContactCreator(_ => Ok());

        Assert.Null(creator.Begin("   ", nameof(ContactType.Organization)));
        api.Verify(a => a.CreateAsync(It.IsAny<NewContact>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// An over-long name is clamped rather than refused, so the gesture still completes; the server's
    /// own <c>[StringLength]</c> stays the real bound.
    /// </summary>
    [Fact]
    public async Task An_over_long_name_is_truncated_to_the_dto_limit()
    {
        NewContact? sent = null;
        var (creator, _, _) = ContactCreator(c => { sent = c; return Ok(); });

        var option = creator.Begin(new string('x', 400), nameof(ContactType.Organization))!;
        await creator.WhenSettledAsync();

        Assert.Equal(128, option.Label.Length);
        Assert.Equal(128, sent!.OrganizationDetails!.LegalName.Length);
    }

    /// <summary>The picked kind reaches the payload — an Organization row must not file a Person.</summary>
    [Theory]
    [InlineData(nameof(ContactType.Organization), ContactType.Organization)]
    [InlineData(nameof(ContactType.Person), ContactType.Person)]
    public async Task The_picked_kind_decides_the_contact_type(string kind, ContactType expected)
    {
        NewContact? sent = null;
        var (creator, _, _) = ContactCreator(c => { sent = c; return Ok(); });

        var option = creator.Begin("Ada Lovelace", kind)!;
        await creator.WhenSettledAsync();

        Assert.Equal(expected, sent!.Type);
        Assert.Equal(expected == ContactType.Person ? "person" : "corporate_fare", option.Icon);
    }

    /// <summary>An unrecognised kind falls back to an Organization rather than failing the gesture.</summary>
    [Fact]
    public async Task An_unknown_kind_falls_back_to_an_organization()
    {
        NewContact? sent = null;
        var (creator, _, _) = ContactCreator(c => { sent = c; return Ok(); });

        creator.Begin("Kiwi", "Martian");
        await creator.WhenSettledAsync();

        Assert.Equal(ContactType.Organization, sent!.Type);
    }

    /// <summary>Several staged creates all settle on one await, and each resolves independently.</summary>
    [Fact]
    public async Task Several_staged_creates_settle_together()
    {
        var calls = 0;
        var (creator, _, _) = ContactCreator(_ => ++calls == 1 ? Ok() : Fail(HttpStatusCode.BadRequest, "nope"));

        var first = creator.Begin("Kiwi", nameof(ContactType.Organization))!;
        var second = creator.Begin("Rema", nameof(ContactType.Organization))!;
        await creator.WhenSettledAsync();

        Assert.Equal(CreatedId.ToString(), creator.Resolve(first.Value));
        Assert.Null(creator.Resolve(second.Value));
    }

    // ── TagQuickCreate ───────────────────────────────────────────────────────

    private static (TagQuickCreate<ExistingTransactionTag> Creator, Mock<ITagsApiClient<ExistingTransactionTag>> Api)
        TagCreator(Func<TagWrite, ApiResult> respond)
    {
        var (creator, api, _) = TagCreator<ExistingTransactionTag>(respond);
        return (creator, api);
    }

    private static (TagQuickCreate<TTag> Creator, Mock<ITagsApiClient<TTag>> Api, Mock<IReferenceDataCache> Cache)
        TagCreator<TTag>(Func<TagWrite, ApiResult> respond)
    {
        var (creator, api, cache, _) = TagCreatorWithNews<TTag>(respond);
        return (creator, api, cache);
    }

    private static (TagQuickCreate<TTag> Creator, Mock<ITagsApiClient<TTag>> Api, Mock<IReferenceDataCache> Cache, Mock<INewsCatalogueCache> News)
        TagCreatorWithNews<TTag>(Func<TagWrite, ApiResult> respond)
    {
        var api = new Mock<ITagsApiClient<TTag>>();
        api.Setup(a => a.CreateAsync(It.IsAny<TagWrite>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((TagWrite t, CancellationToken _) => respond(t));
        var cache = new Mock<IReferenceDataCache>();
        var news = new Mock<INewsCatalogueCache>();
        return (new TagQuickCreate<TTag>(api.Object, cache.Object, news.Object, Snackbar()), api, cache, news);
    }

    [Fact]
    public async Task Resolve_created_rekeys_each_settled_option_to_its_real_id_and_drops_a_failed_one()
    {
        // Answer by name, not call order: both creates resume from one gate on the thread pool, in either order.
        var (creator, gate) = GatedTagCreator(w => w.Name == "Made" ? Ok() : Fail(HttpStatusCode.BadRequest, "no"));
        var made = creator.Begin("Made")!;
        var failed = creator.Begin("Failed")!;
        gate.SetResult();
        await creator.WhenSettledAsync();

        var resolved = creator.ResolveCreated([made, failed]);

        Assert.Equal([new OdsOption(CreatedId.ToString(), "Made")], resolved);
    }

    [Fact]
    public void A_create_refused_before_begin_returns_hands_out_no_option()
    {
        var api = new Mock<ITagsApiClient<ExistingTransactionTag>>();
        api.Setup(a => a.CreateAsync(It.IsAny<TagWrite>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail(HttpStatusCode.BadRequest, "no"));
        var creator = new TagQuickCreate<ExistingTransactionTag>(api.Object, Mock.Of<IReferenceDataCache>(), Mock.Of<INewsCatalogueCache>(), Snackbar());
        var dropped = new List<string>();
        creator.OnCreateFailed = dropped.Add;

        Assert.Null(creator.Begin("Groceries"));
        Assert.Single(dropped);
    }

    /// <summary>
    /// Issue #613: an inline create POSTs at once, so a cancelled dialog still leaves its tag on the server. The
    /// host reports what it minted on close; a second close signal (Esc raises OpenChanged and OnClose) reports
    /// nothing more, and a failed create is never reported.
    /// </summary>
    [Fact]
    public async Task Created_ids_are_taken_once_and_leave_out_a_failed_create()
    {
        var (creator, gate) = GatedTagCreator(w => w.Name == "Made" ? Ok() : Fail(HttpStatusCode.BadRequest, "no"));
        creator.Begin("Made");
        creator.Begin("Failed");
        gate.SetResult();
        await creator.WhenSettledAsync();

        Assert.Equal([CreatedId], creator.TakeCreatedIds());
        Assert.Empty(creator.TakeCreatedIds());
    }

    [Fact]
    public async Task Reporting_on_close_waits_for_a_create_still_in_flight()
    {
        var (creator, gate) = GatedTagCreator(_ => Ok());
        creator.Begin("Made");
        IReadOnlyCollection<Guid>? reported = null;
        var callback = EventCallback.Factory.Create<IReadOnlyCollection<Guid>>(new object(), ids => reported = ids);

        var report = creator.ReportCreatedAsync(callback);
        Assert.Null(reported);
        gate.SetResult();
        await report;

        Assert.Equal([CreatedId], reported);
    }

    [Fact]
    public async Task A_host_with_no_listener_leaves_the_created_ids_untaken()
    {
        var (creator, _) = TagCreator(_ => Ok());
        creator.Begin("Made");

        await creator.ReportCreatedAsync(default);

        Assert.Equal([CreatedId], creator.TakeCreatedIds());
    }

    [Fact]
    public async Task Nothing_is_reported_when_no_create_succeeded()
    {
        var (creator, _) = TagCreator(_ => Fail(HttpStatusCode.Conflict, "taken"));
        var calls = 0;
        var callback = EventCallback.Factory.Create<IReadOnlyCollection<Guid>>(new object(), () => calls++);

        creator.Begin("Taken");
        await creator.ReportCreatedAsync(callback);

        Assert.Equal(0, calls);
    }

    [Fact]
    public void A_tag_reload_is_needed_only_for_an_id_the_page_does_not_hold()
    {
        var known = new Dictionary<Guid, string> { [CreatedId] = "Known" };

        Assert.False(TagQuickCreateHost.NeedsTagReload([CreatedId], known));
        Assert.False(TagQuickCreateHost.NeedsTagReload([], known));
        Assert.True(TagQuickCreateHost.NeedsTagReload([CreatedId, Guid.NewGuid()], known));
    }

    /// <summary>
    /// A creator whose POST is still in flight when Begin returns — it answers only once the gate opens, as an
    /// HTTP call does. Deterministic, unlike a yield, which can finish on the thread pool before Begin returns.
    /// </summary>
    private static (TagQuickCreate<ExistingTransactionTag> Creator, TaskCompletionSource Gate) GatedTagCreator(Func<TagWrite, ApiResult> respond)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new Mock<ITagsApiClient<ExistingTransactionTag>>();
        api.Setup(a => a.CreateAsync(It.IsAny<TagWrite>(), It.IsAny<CancellationToken>()))
            .Returns(async (TagWrite write, CancellationToken _) =>
            {
                await gate.Task;
                return respond(write);
            });
        return (new TagQuickCreate<ExistingTransactionTag>(api.Object, Mock.Of<IReferenceDataCache>(), Mock.Of<INewsCatalogueCache>(), Snackbar()), gate);
    }

    /// <summary>
    /// News tags are cached by the news catalogue, so a tag minted from a feed or article Tags field has to drop
    /// that cache too, or the News and Feeds pages keep offering to create it again.
    /// </summary>
    [Fact]
    public async Task A_created_news_tag_invalidates_the_cached_news_tags_only()
    {
        var (creator, _, cache, news) = TagCreatorWithNews<ExistingNewsTag>(_ => Ok());

        creator.Begin("Climate");
        await creator.WhenSettledAsync();

        news.Verify(n => n.InvalidateTags(), Times.Once);
        cache.Verify(c => c.InvalidateTransactionTags(), Times.Never);
    }

    [Fact]
    public async Task A_failed_news_tag_create_leaves_the_news_cache_alone()
    {
        var (creator, _, _, news) = TagCreatorWithNews<ExistingNewsTag>(_ => Fail(HttpStatusCode.Conflict, "no"));

        creator.Begin("Climate");
        await creator.WhenSettledAsync();

        news.Verify(n => n.InvalidateTags(), Times.Never);
    }

    /// <summary>
    /// Transaction tags are cached for the session, so an inline create has to drop that cache or the
    /// new tag stays missing from every later picker and the picker offers to create it again (#251).
    /// </summary>
    [Fact]
    public async Task A_created_transaction_tag_invalidates_the_cached_tags()
    {
        var (creator, _, cache) = TagCreator<ExistingTransactionTag>(_ => Ok());

        creator.Begin("Groceries");
        await creator.WhenSettledAsync();

        cache.Verify(c => c.InvalidateTransactionTags(), Times.Once);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task A_failed_transaction_tag_create_leaves_the_cache_alone(HttpStatusCode status)
    {
        var (creator, _, cache) = TagCreator<ExistingTransactionTag>(_ => Fail(status, "no"));

        creator.Begin("Groceries");
        await creator.WhenSettledAsync();

        cache.Verify(c => c.InvalidateTransactionTags(), Times.Never);
    }

    [Fact]
    public async Task A_throwing_transaction_tag_create_leaves_the_cache_alone()
    {
        var (creator, _, cache) = TagCreator<ExistingTransactionTag>(_ => throw new HttpRequestException("offline"));

        creator.Begin("Groceries");
        await creator.WhenSettledAsync();

        cache.Verify(c => c.InvalidateTransactionTags(), Times.Never);
    }

    /// <summary>The other tag vocabularies aren't cached, so their creates touch nothing.</summary>
    [Fact]
    public async Task A_created_journal_tag_does_not_touch_the_cache()
    {
        var (creator, _, cache) = TagCreator<ExistingJournalTag>(_ => Ok());

        var option = creator.Begin("Travel")!;
        await creator.WhenSettledAsync();

        Assert.Equal(CreatedId.ToString(), creator.Resolve(option.Value));
        cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task A_staged_tag_resolves_to_the_id_the_server_issued()
    {
        TagWrite? sent = null;
        var (creator, _) = TagCreator(t => { sent = t; return Ok(); });

        var option = creator.Begin("Groceries")!;
        await creator.WhenSettledAsync();

        Assert.Equal(CreatedId.ToString(), creator.Resolve(option.Value));
        Assert.Equal("Groceries", sent!.Name);
        Assert.Null(sent.Description);
        Assert.False(sent.Archived);
    }

    /// <summary>
    /// A conflict is a plain failure here, unlike the contact side: the tag services that DO guard a
    /// duplicate name refuse it outright, and there is nothing this can link to instead.
    /// </summary>
    [Fact]
    public async Task A_conflicting_tag_resolves_to_null_and_reports_its_temporary_id()
    {
        string? failed = null;
        var (creator, gate) = GatedTagCreator(_ => Fail(HttpStatusCode.Conflict, "taken"));
        creator.OnCreateFailed = id => failed = id;

        var option = creator.Begin("Groceries")!;
        gate.SetResult();
        await creator.WhenSettledAsync();

        Assert.Null(creator.Resolve(option.Value));
        Assert.Equal(option.Value, failed);
    }

    [Fact]
    public async Task An_over_long_tag_name_is_truncated_to_the_dto_limit()
    {
        TagWrite? sent = null;
        var (creator, _) = TagCreator(t => { sent = t; return Ok(); });

        var option = creator.Begin(new string('x', 200))!;
        await creator.WhenSettledAsync();

        Assert.Equal(TagWrite.MaxNameLength, option.Label.Length);
        Assert.Equal(TagWrite.MaxNameLength, sent!.Name.Length);
    }

    [Fact]
    public void A_blank_tag_name_stages_nothing()
    {
        var (creator, api) = TagCreator(_ => Ok());

        Assert.Null(creator.Begin(" "));
        api.Verify(a => a.CreateAsync(It.IsAny<TagWrite>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void An_unstaged_tag_id_passes_through_unchanged()
    {
        var (creator, _) = TagCreator(_ => Ok());
        var real = Guid.NewGuid().ToString();

        Assert.Equal(real, creator.Resolve(real));
    }

    /// <summary>Awaiting with nothing staged is a no-op, not a hang — the common case on any save.</summary>
    [Fact]
    public async Task Settling_with_nothing_staged_completes()
    {
        var (contacts, _, _) = ContactCreator(_ => Ok());
        var (tags, _) = TagCreator(_ => Ok());

        await contacts.WhenSettledAsync();
        await tags.WhenSettledAsync();
    }
}
