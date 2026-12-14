using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient.Auth;
using Odyssey.Client.Pages.Account;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// <c>/account</c>'s email section (issue #246). It used to be a design preview that reported success without a
/// request; these render it over the real <see cref="AuthApiClient"/> and pin the request it sends, what each
/// outcome shows, where focus goes and the form semantics its accessibility review asked for.
/// </summary>
public class AccountEmailSectionTests
{
    private const string Current = "owner@example.com";

    static AccountEmailSectionTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void The_change_posts_the_new_address_and_password_to_the_first_party_endpoint()
    {
        var (ctx, cut, handler) = Render();
        using (ctx)
        {
            Submit(cut, "new@example.com", "hunter2");

            cut.WaitForAssertion(() => Assert.Single(handler.Requests));
            var request = handler.Requests[0];
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/account/email", request.Path);
            using var body = JsonDocument.Parse(request.Body!);
            Assert.Equal("new@example.com", body.RootElement.GetProperty("newEmail").GetString());
            Assert.Equal("hunter2", body.RootElement.GetProperty("currentPassword").GetString());
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.BadRequest)]
    public void The_password_is_cleared_whatever_the_outcome(HttpStatusCode status)
    {
        var (ctx, cut, _) = Render(_ => Problem(status, "Incorrect password."));
        using (ctx)
        {
            Submit(cut, "new@example.com", "hunter2");

            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-alert")));
            Assert.Equal(string.Empty, PasswordInput(cut).GetAttribute("value") ?? string.Empty);
        }
    }

    [Fact]
    public void Success_shows_a_status_alert_and_nothing_else_announces_it()
    {
        var (ctx, cut, _) = Render();
        using (ctx)
        {
            Submit(cut, "new@example.com", "hunter2");

            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-alert")));
            var alert = cut.Find(".mud-alert");
            Assert.Contains("mud-alert-filled-success", alert.ClassName, StringComparison.Ordinal);
            Assert.Equal("status", alert.GetAttribute("role"));
            Assert.Contains("Check your new inbox.", alert.TextContent, StringComparison.Ordinal);
            AssertNoSecondAnnouncement(ctx, cut);
        }
    }

    [Fact]
    public void A_refusal_shows_the_servers_wording_in_one_assertive_alert()
    {
        var (ctx, cut, _) = Render(_ => Problem(HttpStatusCode.BadRequest, "Incorrect password."));
        using (ctx)
        {
            Submit(cut, "new@example.com", "wrong");

            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-alert")));
            var alert = cut.Find(".mud-alert");
            Assert.Contains("mud-alert-filled-error", alert.ClassName, StringComparison.Ordinal);
            Assert.Equal("alert", alert.GetAttribute("role"));
            Assert.Contains("Incorrect password.", alert.TextContent, StringComparison.Ordinal);
            AssertNoSecondAnnouncement(ctx, cut);
        }
    }

    /// <summary>
    /// A refusal is attributed to the password field, keeps the address the user typed, and moves focus to the
    /// outcome as a success does.
    /// </summary>
    [Fact]
    public void A_refusal_marks_the_password_field_keeps_the_new_address_and_takes_focus()
    {
        var (ctx, cut, _) = Render(_ => Problem(HttpStatusCode.BadRequest, "Incorrect password."));
        using (ctx)
        {
            var outcomeRef = ElementRef(cut.FindAll(".acc-outcome")[0]);

            Submit(cut, "new@example.com", "wrong");

            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-alert")));
            Assert.Contains("Re-enter your current password.", cut.Markup, StringComparison.Ordinal);
            Assert.Equal("new@example.com", cut.Find("form input[type=email]").GetAttribute("value"));
            Assert.Equal(outcomeRef, FocusedRef(ctx));
        }
    }

    /// <summary>
    /// WCAG 2.4.3: the submit is disabled while saving and the cleared password keeps it disabled, so focus is moved
    /// to the outcome rather than left to fall to <c>&lt;body&gt;</c>.
    /// </summary>
    [Fact]
    public void Focus_moves_to_the_change_outcome()
    {
        var (ctx, cut, _) = Render();
        using (ctx)
        {
            var outcome = cut.FindAll(".acc-outcome")[0];
            Assert.Equal("-1", outcome.GetAttribute("tabindex"));
            var outcomeRef = ElementRef(outcome);

            Submit(cut, "new@example.com", "hunter2");

            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-alert")));
            Assert.Equal(outcomeRef, FocusedRef(ctx));
            Assert.True(SubmitButton(cut).HasAttribute("disabled"));
        }
    }

    /// <summary>The resend card removes its button on success, so it moves focus to its own outcome too.</summary>
    [Fact]
    public void Focus_moves_to_the_resend_outcome_once_the_button_is_gone()
    {
        var (ctx, cut, handler) = Render();
        using (ctx)
        {
            var outcome = cut.FindAll(".acc-outcome")[1];
            Assert.Equal("-1", outcome.GetAttribute("tabindex"));
            var outcomeRef = ElementRef(outcome);

            cut.FindAll("button").Single(b => b.TextContent.Trim() == "Resend").Click();

            cut.WaitForAssertion(() => Assert.Contains("Sent — check your inbox", cut.Markup, StringComparison.Ordinal));
            Assert.Contains(handler.Requests, r => r.Path == "/resendConfirmationEmail");
            Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Trim() == "Resend");
            Assert.Equal(outcomeRef, FocusedRef(ctx));
        }
    }

    [Fact]
    public void The_fields_are_a_form_with_a_submit_button_and_declare_their_input_purpose()
    {
        var (ctx, cut, _) = Render();
        using (ctx)
        {
            var form = cut.Find("form");
            Assert.Equal("submit", SubmitButton(cut).GetAttribute("type"));
            Assert.Contains(SubmitButton(cut), form.QuerySelectorAll("button"));
            Assert.Equal("email", form.QuerySelector("input[type=email]")!.GetAttribute("autocomplete"));
            Assert.Equal("current-password", PasswordInput(cut).GetAttribute("autocomplete"));
        }
    }

    private static (BunitContext Ctx, IRenderedComponent<AccountEmailSection> Cut, RecordingHttpHandler Handler) Render(
        Func<HttpRequestMessage, HttpResponseMessage>? respond = null)
    {
        var handler = new RecordingHttpHandler(respond ?? (_ => new HttpResponseMessage(HttpStatusCode.OK)));
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(sp => new AuthApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, new AntiforgeryTokenStore(sp)));

        var cut = ctx.Render<AccountEmailSection>(parameters => parameters
            .Add(p => p.Email, Current)
            .Add(p => p.EmailConfirmed, false));
        return (ctx, cut, handler);
    }

    private static HttpResponseMessage Problem(HttpStatusCode status, string detail) =>
        (int)status < 400
            ? new HttpResponseMessage(status)
            : RecordingHttpHandler.Problem(JsonSerializer.Serialize(new { title = "Refused", status = (int)status, detail }), status);

    private static void Submit(IRenderedComponent<AccountEmailSection> cut, string email, string password)
    {
        cut.Find("form input[type=email]").Input(email);
        PasswordInput(cut).Input(password);
        cut.Find("form").Submit();
    }

    private static IElement PasswordInput(IRenderedComponent<AccountEmailSection> cut) => cut.Find("form input[type=password]");

    private static IElement SubmitButton(IRenderedComponent<AccountEmailSection> cut) =>
        cut.FindAll("button").Single(b => b.TextContent.Contains("Update email", StringComparison.Ordinal));

    /// <summary>
    /// The element's capture id, read on the render that inserted it: bUnit prints it empty on a later render that
    /// keeps the element in place.
    /// </summary>
    private static string ElementRef(IElement element)
    {
        var id = element.GetAttribute("blazor:elementReference");
        Assert.False(string.IsNullOrEmpty(id));
        return id;
    }

    private static string FocusedRef(BunitContext ctx) =>
        ((ElementReference)ctx.JSInterop.VerifyFocusAsyncInvoke().Arguments[0]!).Id;

    /// <summary>
    /// WCAG 1.1.1/4.1.3: the hand-rolled banner exposed its ligature icon as text, and a snackbar beside the alert
    /// announced every failure twice.
    /// </summary>
    private static void AssertNoSecondAnnouncement(BunitContext ctx, IRenderedComponent<AccountEmailSection> cut)
    {
        Assert.Empty(cut.FindAll(".material-icons"));
        Assert.Empty(ctx.Services.GetRequiredService<ISnackbar>().ShownSnackbars);
    }
}
