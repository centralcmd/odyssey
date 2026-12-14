using System.Net;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Covers <see cref="ApiInteropExtensions"/> and <see cref="PagedLoad{T}"/> — the seam every one of
/// the client's list and write surfaces goes through to turn an <see cref="ApiResult{T}"/> into
/// rendered state plus, on failure, a toast.
/// </summary>
/// <remarks>
/// The distinction being pinned is Empty versus Error. A failed fetch that falls back to an empty
/// list renders the onboarding empty state — "No contracts yet — Add a contract…" — after a 500,
/// telling the user their data is gone. That regression shipped on three Photos surfaces during the
/// typed-client migration, which is why the toast and the state are produced by one helper instead
/// of by each page. <see cref="ListPageContractTests"/> lints that the pages hold a failure flag;
/// these tests pin that the helpers actually set one and say something.
/// </remarks>
public class ApiInteropTests
{
    private sealed record Row(string Name);

    private static ApiResult<T> Failed<T>(string detail = "boom") =>
        ApiResult<T>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Detail = detail });

    private static ApiResult FailedWrite(string detail = "boom") =>
        ApiResult.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Detail = detail });

    private static PagedResult<Row> Page(params Row[] rows) =>
        new() { Items = rows, Offset = 0, Limit = 25, TotalCount = rows.Length };

    // ── OrToast ──────────────────────────────────────────────────────────────

    [Fact]
    public void OrToast_returns_the_value_and_says_nothing_on_success()
    {
        var snackbar = new RecordingSnackbar();

        var value = ApiResult<Row>.Success(new Row("a"), HttpStatusCode.OK).OrToast(snackbar, "Unable to save");

        Assert.Equal(new Row("a"), value);
        Assert.Empty(snackbar.Toasts);
    }

    [Fact]
    public void OrToast_returns_null_and_toasts_the_lead_with_the_detail_on_failure()
    {
        var snackbar = new RecordingSnackbar();

        var value = Failed<Row>("Name is required").OrToast(snackbar, "Unable to save account");

        Assert.Null(value);
        Assert.Equal(("Unable to save account: Name is required", Severity.Error), Assert.Single(snackbar.Toasts));
    }

    // ── ValueOrToast / ItemsOrToast ──────────────────────────────────────────

    [Fact]
    public void ValueOrToast_uses_the_fallback_and_the_app_wide_load_wording_on_failure()
    {
        var snackbar = new RecordingSnackbar();

        var value = Failed<int>("timeout").ValueOrToast(snackbar, "the balance", -1);

        Assert.Equal(-1, value);
        Assert.Equal(("Unable to load the balance: timeout", Severity.Error), Assert.Single(snackbar.Toasts));
    }

    /// <summary>A 204 (or a body that deserialized to null) is a success, not a failure — it must
    /// take the fallback without toasting.</summary>
    [Fact]
    public void ValueOrToast_falls_back_on_a_null_body_without_toasting()
    {
        var snackbar = new RecordingSnackbar();

        var value = ApiResult<string>.Success(null, HttpStatusCode.NoContent).ValueOrToast(snackbar, "the note", "—");

        Assert.Equal("—", value);
        Assert.Empty(snackbar.Toasts);
    }

    [Fact]
    public void ItemsOrToast_returns_an_empty_list_and_toasts_on_failure()
    {
        var snackbar = new RecordingSnackbar();

        var items = Failed<List<Row>>().ItemsOrToast(snackbar, "accounts");

        Assert.Empty(items);
        Assert.Equal("Unable to load accounts: boom", Assert.Single(snackbar.Toasts).Message);
    }

    // ── PagedOrToast: the Empty-vs-Error pairing ─────────────────────────────

    /// <summary>Zero rows from a healthy endpoint is the Empty state: successful, and silent.</summary>
    [Fact]
    public void PagedOrToast_reports_success_for_a_page_with_no_rows()
    {
        var snackbar = new RecordingSnackbar();

        var load = ApiResult<PagedResult<Row>>.Success(Page(), HttpStatusCode.OK).PagedOrToast(snackbar, "contracts");

        Assert.True(load.IsSuccess);
        Assert.Empty(load.Items);
        Assert.Empty(snackbar.Toasts);
    }

    /// <summary>The regression this helper exists for: a failure must be distinguishable from
    /// "you have none yet", and must say so.</summary>
    [Fact]
    public void PagedOrToast_reports_failure_and_toasts_rather_than_looking_empty()
    {
        var snackbar = new RecordingSnackbar();

        var load = Failed<PagedResult<Row>>().PagedOrToast(snackbar, "contracts");

        Assert.False(load.IsSuccess);
        Assert.Empty(load.Items);
        Assert.Equal("Unable to load contracts: boom", Assert.Single(snackbar.Toasts).Message);
    }

    [Fact]
    public void PagedOrToast_carries_the_window_and_total_through_on_success()
    {
        var snackbar = new RecordingSnackbar();
        var page = new PagedResult<Row> { Items = [new("a")], Offset = 50, Limit = 25, TotalCount = 300 };

        var load = ApiResult<PagedResult<Row>>.Success(page, HttpStatusCode.OK).PagedOrToast(snackbar, "contracts");

        Assert.Equal(50, load.Offset);
        Assert.Equal(25, load.Limit);
        Assert.Equal(300, load.TotalCount);
    }

    [Fact]
    public void PagedItemsOrToast_returns_the_rows_and_still_toasts_on_failure()
    {
        var snackbar = new RecordingSnackbar();

        Assert.Equal(
            [new Row("a")],
            ApiResult<PagedResult<Row>>.Success(Page(new Row("a")), HttpStatusCode.OK)
                .PagedItemsOrToast(snackbar, "photos"));
        Assert.Empty(snackbar.Toasts);

        Assert.Empty(Failed<PagedResult<Row>>().PagedItemsOrToast(snackbar, "photos"));
        Assert.Single(snackbar.Toasts);
    }

    // ── Toast (writes) ───────────────────────────────────────────────────────

    [Fact]
    public void Toast_reports_success_and_shows_the_success_message_when_one_is_given()
    {
        var snackbar = new RecordingSnackbar();

        Assert.True(ApiResult.Success(HttpStatusCode.NoContent).Toast(snackbar, "Unable to save", "Saved"));
        Assert.Equal(("Saved", Severity.Success), Assert.Single(snackbar.Toasts));
    }

    /// <summary>Most writes are confirmed by the row updating on screen, so a success with no message
    /// must stay silent rather than toasting an empty string.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Toast_stays_silent_on_success_without_a_message(string? successMessage)
    {
        var snackbar = new RecordingSnackbar();

        Assert.True(ApiResult.Success(HttpStatusCode.NoContent).Toast(snackbar, "Unable to save", successMessage));
        Assert.Empty(snackbar.Toasts);
    }

    [Fact]
    public void Toast_reports_failure_and_never_shows_the_success_message()
    {
        var snackbar = new RecordingSnackbar();

        Assert.False(FailedWrite("Name is required").Toast(snackbar, "Unable to save account", "Saved"));
        Assert.Equal(("Unable to save account: Name is required", Severity.Error), Assert.Single(snackbar.Toasts));
    }

    /// <summary>
    /// A failed write passes <c>requireInteraction</c> (WCAG 2.2.1, issue #517): the error stays until dismissed and
    /// is keyed uniquely, so a second identical refusal is shown again rather than swallowed as a duplicate.
    /// </summary>
    [Fact]
    public void Toast_with_requireInteraction_keeps_a_failure_until_dismissed_and_keys_each_one_apart()
    {
        var snackbar = new RecordingSnackbar();

        Assert.False(FailedWrite("Locked").Toast(snackbar, "Unable to save", requireInteraction: true));
        Assert.False(FailedWrite("Locked").Toast(snackbar, "Unable to save", requireInteraction: true));

        Assert.All(snackbar.Toasts, toast => Assert.Equal(("Unable to save: Locked", Severity.Error), toast));
        Assert.All(snackbar.Settings, shown => Assert.True(shown.Options.RequireInteraction));
        Assert.All(snackbar.Settings, shown => Assert.False(string.IsNullOrEmpty(shown.Key)));
        Assert.NotEqual(snackbar.Settings[0].Key, snackbar.Settings[1].Key);
    }

    /// <summary>Without the flag a failure keeps MudBlazor's default timing: a transient toast with no key.</summary>
    [Fact]
    public void Toast_without_requireInteraction_leaves_a_failure_transient()
    {
        var snackbar = new RecordingSnackbar();

        Assert.False(FailedWrite("Locked").Toast(snackbar, "Unable to load preferences"));

        var shown = Assert.Single(snackbar.Settings);
        Assert.NotEqual(true, shown.Options.RequireInteraction);
        Assert.True(string.IsNullOrEmpty(shown.Key));
    }

    /// <summary>The flag only governs a failure: a success message stays an ordinary, transient toast.</summary>
    [Fact]
    public void Toast_with_requireInteraction_leaves_a_success_message_transient()
    {
        var snackbar = new RecordingSnackbar();

        Assert.True(ApiResult.Success(HttpStatusCode.NoContent).Toast(snackbar, "Unable to save", "Saved", requireInteraction: true));

        Assert.Equal(("Saved", Severity.Success), Assert.Single(snackbar.Toasts));
        Assert.NotEqual(true, Assert.Single(snackbar.Settings).Options.RequireInteraction);
    }

    // ── Toast<T> (a typed result whose value the caller reads itself) ────────

    [Fact]
    public void Typed_Toast_reports_success_without_touching_the_value()
    {
        var snackbar = new RecordingSnackbar();
        var result = ApiResult<Row>.Success(new Row("a"), HttpStatusCode.OK);

        Assert.True(result.Toast(snackbar, "Unable to save", "Saved"));

        Assert.Equal(("Saved", Severity.Success), Assert.Single(snackbar.Toasts));
        Assert.Equal(new Row("a"), result.Value);
    }

    /// <summary>A success whose body is null (a 204) is still a success: no error toast.</summary>
    [Fact]
    public void Typed_Toast_treats_a_null_success_body_as_success()
    {
        var snackbar = new RecordingSnackbar();

        Assert.True(ApiResult<Row>.Success(null, HttpStatusCode.NoContent).Toast(snackbar, "Unable to save"));
        Assert.Empty(snackbar.Toasts);
    }

    [Fact]
    public void Typed_Toast_reports_failure_with_the_lead_and_detail_and_honours_requireInteraction()
    {
        var snackbar = new RecordingSnackbar();

        Assert.False(Failed<Row>("Name is required").Toast(snackbar, "Couldn't save settings", "Saved", requireInteraction: true));

        Assert.Equal(("Couldn't save settings: Name is required", Severity.Error), Assert.Single(snackbar.Toasts));
        Assert.True(Assert.Single(snackbar.Settings).Options.RequireInteraction);
    }

    /// <summary>
    /// A request that never reached the server has no problem body. The toast must still carry a
    /// human-readable reason rather than a bare lead with a dangling colon.
    /// </summary>
    [Fact]
    public void A_transport_failure_still_produces_a_readable_message()
    {
        var snackbar = new RecordingSnackbar();

        Assert.False(ApiResult.Failure(new HttpRequestException("Connection refused"))
            .Toast(snackbar, "Unable to save account"));
        Assert.Equal("Unable to save account: Connection refused", Assert.Single(snackbar.Toasts).Message);
    }

    // ── PagedLoad ────────────────────────────────────────────────────────────

    [Fact]
    public void A_failed_PagedLoad_reads_as_an_empty_window_without_claiming_success()
    {
        var load = PagedLoad<Row>.Failure();

        Assert.False(load.IsSuccess);
        Assert.Empty(load.Items);
        Assert.Equal(0, load.TotalCount);
        Assert.Equal(0, load.Offset);
        Assert.Equal(0, load.Limit);
    }

    /// <summary>
    /// <c>From</c> keys off the value, not the status: a 200 whose body deserialized to null is not a
    /// usable page, and treating it as one would render an empty list as a successful load.
    /// </summary>
    [Fact]
    public void From_treats_a_success_with_no_body_as_a_failure()
    {
        Assert.False(PagedLoad<Row>.From(ApiResult<PagedResult<Row>>.Success(null, HttpStatusCode.OK)).IsSuccess);
        Assert.False(PagedLoad<Row>.From(Failed<PagedResult<Row>>()).IsSuccess);
        Assert.True(PagedLoad<Row>.From(ApiResult<PagedResult<Row>>.Success(Page(), HttpStatusCode.OK)).IsSuccess);
    }

    // ── ToastOrFields ────────────────────────────────────────────────────────
    // The write-side counterpart of the Empty-vs-Error rule above: a rejection the form cannot place
    // on a control must still reach the user somehow. The failure mode is the same shape — silence
    // that looks like nothing happened.

    private static ApiResult FailedWithFields(params (string Field, string Message)[] errors) =>
        ApiResult.Failure(HttpStatusCode.UnprocessableEntity, new ApiProblem
        {
            Detail = "boom",
            Errors = errors.ToDictionary(e => e.Field, e => new[] { e.Message }, StringComparer.OrdinalIgnoreCase),
        });

    [Fact]
    public void ToastOrFields_returns_true_and_toasts_the_success_message()
    {
        var snackbar = new RecordingSnackbar();

        var ok = ApiResult.Success(HttpStatusCode.OK)
            .ToastOrFields(snackbar, "Unable to save", (_, _) => true, "Saved.");

        Assert.True(ok);
        Assert.Equal(("Saved.", Severity.Success), Assert.Single(snackbar.Toasts));
    }

    [Fact]
    public void ToastOrFields_routes_a_recognised_field_to_the_form_and_stays_quiet()
    {
        var snackbar = new RecordingSnackbar();
        var assigned = new List<(string, string)>();

        var ok = FailedWithFields(("InsurerIds", "Too many insurers."))
            .ToastOrFields(snackbar, "Unable to save", (field, message) =>
            {
                assigned.Add((field, message));
                return true;
            });

        Assert.False(ok);
        Assert.Equal(("InsurerIds", "Too many insurers."), Assert.Single(assigned));
        // Placed on its control, so no toast — the message is already where the user is looking.
        Assert.Empty(snackbar.Toasts);
    }

    [Fact]
    public void ToastOrFields_toasts_a_field_the_form_does_not_recognise()
    {
        var snackbar = new RecordingSnackbar();

        var ok = FailedWithFields(("SomethingElse", "Not a field this form knows."))
            .ToastOrFields(snackbar, "Unable to save", (_, _) => false);

        Assert.False(ok);
        var toast = Assert.Single(snackbar.Toasts);
        Assert.Equal(Severity.Error, toast.Severity);
        Assert.Contains("Not a field this form knows.", toast.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The mixed case, and the reason this helper's loop cannot key off "did anything get placed?".
    /// A response naming two fields where the form knows one must still surface the other: reporting
    /// only the recognised half would drop a rejection the server made, with no toast, no field
    /// marking and no trace — which is precisely the vanishing the contract rules out.
    /// </summary>
    [Fact]
    public void ToastOrFields_still_toasts_an_unrecognised_field_when_another_one_was_placed()
    {
        var snackbar = new RecordingSnackbar();

        var ok = FailedWithFields(
                ("InsurerIds", "Too many insurers."),
                ("SomethingElse", "This one has nowhere to go."))
            .ToastOrFields(snackbar, "Unable to save",
                (field, _) => field == "InsurerIds");

        Assert.False(ok);
        var toast = Assert.Single(snackbar.Toasts);
        Assert.Contains("This one has nowhere to go.", toast.Message, StringComparison.Ordinal);
        // The placed one is NOT repeated in the toast — it is already on its control.
        Assert.DoesNotContain("Too many insurers.", toast.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ToastOrFields_toasts_the_detail_when_the_failure_named_no_field_at_all()
    {
        var snackbar = new RecordingSnackbar();

        var ok = FailedWrite("The server said no.")
            .ToastOrFields(snackbar, "Unable to save", (_, _) => true);

        Assert.False(ok);
        var toast = Assert.Single(snackbar.Toasts);
        Assert.Contains("The server said no.", toast.Message, StringComparison.Ordinal);
        Assert.Contains("Unable to save", toast.Message, StringComparison.Ordinal);
    }
}
