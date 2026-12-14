using System.Net;
using System.Text;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient.Auth;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Account;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// <c>/account</c>'s email section (issue #246). It used to be a design preview that reported success without a
/// request; these render it against a recorded HTTP handler and check that it goes through the first-party endpoint
/// and keeps the accessibility properties its review asked for.
/// </summary>
public class AccountEmailSectionTests
{
    private const string Current = "kari@example.test";

    [Fact]
    public async Task The_change_posts_to_the_first_party_endpoint_and_clears_the_password()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.NoContent));
        var handler = Handler(ctx);
        var cut = Render(ctx);

        await SubmitAsync(cut, "new@example.test", "hunter2!");

        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("/api/account/email", handler.LastPath);
        Assert.Contains("\"newEmail\":\"new@example.test\"", handler.LastBody, StringComparison.Ordinal);
        Assert.Contains("\"currentPassword\":\"hunter2!\"", handler.LastBody, StringComparison.Ordinal);
        Assert.DoesNotContain(handler.Requests, r => r.Path!.Contains("manage/info", StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Equal("", Password(cut).GetAttribute("value") ?? ""));
    }

    /// <summary>
    /// WCAG 1.1.1/4.1.3: the outcome is an <c>OdsAlert</c> — the hand-rolled banner exposed its ligature icon as text,
    /// and a snackbar beside the alert announced every outcome twice. WCAG 2.4.3: the submit stays disabled (the
    /// password is cleared), so focus moves to the outcome rather than falling to <c>&lt;body&gt;</c>.
    /// </summary>
    [Fact]
    public async Task A_success_is_one_alert_that_takes_focus()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.NoContent));
        var cut = Render(ctx);

        await SubmitAsync(cut, "new@example.test", "hunter2!");

        cut.WaitForAssertion(() => Assert.Equal(Severity.Success, Assert.Single(cut.FindComponents<OdsAlert>()).Instance.Severity));
        AssertOutcomeTookFocus(ctx, cut, cut.Find(".acc-outcome"), "_outcomeRef");
        Assert.Empty(ctx.Services.GetRequiredService<ISnackbar>().ShownSnackbars);
        Assert.Empty(cut.Find(".acc-outcome").QuerySelectorAll(".material-icons"));
        Assert.True(Submit(cut).HasAttribute("disabled"));
    }

    [Fact]
    public async Task A_refusal_shows_the_servers_wording_once_marks_the_password_and_takes_focus()
    {
        var problem = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{\"title\":\"Bad request\",\"status\":400,\"detail\":\"Incorrect password.\"}",
                Encoding.UTF8, "application/problem+json"),
        };
        await using var ctx = NewContext(new RecordingHttpHandler(_ => problem));
        var cut = Render(ctx);

        await SubmitAsync(cut, "new@example.test", "wrong");

        cut.WaitForAssertion(() =>
        {
            var alert = Assert.Single(cut.FindComponents<OdsAlert>());
            Assert.Equal(Severity.Error, alert.Instance.Severity);
            Assert.Contains("Incorrect password.", alert.Markup, StringComparison.Ordinal);
        });
        Assert.Contains("Re-enter your current password.", cut.Markup, StringComparison.Ordinal);
        Assert.Equal("new@example.test", Email(cut).GetAttribute("value"));
        AssertOutcomeTookFocus(ctx, cut, cut.Find(".acc-outcome"), "_outcomeRef");
        Assert.Empty(ctx.Services.GetRequiredService<ISnackbar>().ShownSnackbars);
    }

    [Fact]
    public async Task The_fields_are_a_form_and_declare_their_input_purpose()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.NoContent));
        var cut = Render(ctx);

        var form = cut.Find("form");
        Assert.Equal("email", Email(cut).GetAttribute("autocomplete"));
        Assert.Equal("current-password", Password(cut).GetAttribute("autocomplete"));
        Assert.NotNull(form.QuerySelector("input[type=email]"));
        Assert.NotNull(form.QuerySelector("input[type=password]"));
        Assert.Equal("submit", Submit(cut).GetAttribute("type"));
    }

    /// <summary>The resend card removes its button on success, so its outcome takes focus too.</summary>
    [Fact]
    public async Task A_resent_confirmation_replaces_the_button_with_a_status_that_takes_focus()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.OK));
        var handler = Handler(ctx);
        var cut = Render(ctx, confirmed: false);

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Contains("Resend", StringComparison.Ordinal)).Click());

        Assert.Equal("/resendConfirmationEmail", handler.LastPath);
        cut.WaitForAssertion(() => Assert.Contains("Sent — check your inbox", cut.Find("[role=status]").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("Resend", StringComparison.Ordinal));
        AssertOutcomeTookFocus(ctx, cut, cut.Find("[role=status]").ParentElement!, "_resendOutcomeRef");
    }

    private static BunitContext NewContext(RecordingHttpHandler handler)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(handler);
        ctx.Services.AddSingleton(sp => new AuthApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, new AntiforgeryTokenStore(sp)));
        return ctx;
    }

    private static RecordingHttpHandler Handler(BunitContext ctx) => ctx.Services.GetRequiredService<RecordingHttpHandler>();

    private static IRenderedComponent<AccountEmailSection> Render(BunitContext ctx, bool confirmed = true) =>
        ctx.Render<AccountEmailSection>(p => p.Add(s => s.Email, Current).Add(s => s.EmailConfirmed, confirmed));

    private static AngleSharp.Dom.IElement Email(IRenderedComponent<AccountEmailSection> cut) => cut.Find("input[type=email]");

    private static AngleSharp.Dom.IElement Password(IRenderedComponent<AccountEmailSection> cut) => cut.Find("input[type=password]");

    private static AngleSharp.Dom.IElement Submit(IRenderedComponent<AccountEmailSection> cut) => cut.Find("form button");

    private static async Task SubmitAsync(IRenderedComponent<AccountEmailSection> cut, string email, string password)
    {
        await cut.InvokeAsync(() => Email(cut).Input(email));
        await cut.InvokeAsync(() => Password(cut).Input(password));
        await cut.InvokeAsync(() => cut.Find("form").Submit());
    }

    /// <summary>The outcome is focusable and <c>FocusAsync</c> was called on the element the section holds for it.</summary>
    private static void AssertOutcomeTookFocus(BunitContext ctx, IRenderedComponent<AccountEmailSection> cut, AngleSharp.Dom.IElement outcome, string reference)
    {
        Assert.Equal("-1", outcome.GetAttribute("tabindex"));
        var focused = ctx.JSInterop.Invocations
            .Where(i => i.Identifier.EndsWith("domWrapper.focus", StringComparison.Ordinal))
            .Select(i => ((ElementReference)i.Arguments[0]!).Id);
        Assert.Contains(ComponentState.Get<ElementReference>(cut.Instance, reference).Id, focused);
    }
}
