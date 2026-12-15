using System.Net;
using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using Odyssey.ApiClient.Auth;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Auth;
using Odyssey.Client.Components;
using Odyssey.Client.Layout;
using Odyssey.Client.Pages.Account;
using Odyssey.Client.Pages.Auth;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The password surfaces (issues #405 and #406), rendered: the forgot/reset pages, the shared current → new → confirm
/// triad, <c>/account</c>'s section and the forced-reset gate. Each defect pinned here compiles, renders and looks
/// right to anyone not reading the accessibility tree, so the assertions are on roles, focus targets, input-purpose
/// tokens and the requests sent. The rules that keep one copy of the password policy stay source-lints in
/// <see cref="PasswordSurfaceSourceTests"/>.
/// </summary>
public class PasswordSurfaceTests
{
    private const string StrongPassword = "Correct-Horse-Battery-9";

    static PasswordSurfaceTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    // ── The entry point and the page contract ────────────────────────────────

    /// <summary>Without the link the feature is unreachable: a user who forgot their password has no other way in.</summary>
    [Fact]
    public async Task The_login_page_links_to_the_forgot_password_page()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());
        ctx.Services.AddSingleton<CookieAuthenticationStateProvider>();

        var login = ctx.Render<Login>();

        Assert.Contains(login.FindAll("a"), a => a.GetAttribute("href") == "/forgot-password");
    }

    [Theory]
    [InlineData(typeof(ForgotPassword))]
    [InlineData(typeof(ResetPassword))]
    public void Both_reset_pages_are_anonymous_and_use_the_auth_layout(Type page)
    {
        Assert.NotNull(page.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Equal(typeof(AuthLayout), page.GetCustomAttribute<LayoutAttribute>()?.LayoutType);
    }

    // ── Outcome panels: OdsAlert derives the live role from the severity ─────

    [Fact]
    public async Task A_sent_reset_link_is_announced_politely_and_moves_focus_to_its_heading()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());
        var page = ctx.Render<ForgotPassword>();
        Assert.Empty(FocusCalls(ctx));

        page.Find("input[type=email]").Input("someone@example.com");
        ButtonNamed(page, "Send reset link").Click();

        page.WaitForAssertion(() => Assert.Equal("Check your email", page.Find("h1").TextContent.Trim()));
        Assert.Equal("status", page.Find(".mud-alert").GetAttribute("role"));
        var heading = page.Find("h1");
        Assert.Equal("-1", heading.GetAttribute("tabindex"));
        Assert.Equal([heading.GetAttribute("blazor:elementReference")!], FocusCalls(ctx));
    }

    /// <summary>
    /// "Send again" unmounts the button the user just pressed, so the Request panel's heading must take focus or
    /// focus falls to <c>&lt;body&gt;</c> (WCAG 2.4.3).
    /// </summary>
    [Fact]
    public async Task Send_again_returns_focus_to_the_request_heading()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());
        var page = ctx.Render<ForgotPassword>();
        page.Find("input[type=email]").Input("someone@example.com");
        ButtonNamed(page, "Send reset link").Click();
        page.WaitForAssertion(() => Assert.Equal("Check your email", page.Find("h1").TextContent.Trim()));

        ButtonNamed(page, "Send again").Click();

        page.WaitForAssertion(() => Assert.Equal("Reset your password", page.Find("h1").TextContent.Trim()));
        var heading = page.Find("h1");
        Assert.Equal("-1", heading.GetAttribute("tabindex"));
        page.WaitForAssertion(() => Assert.Equal(heading.GetAttribute("blazor:elementReference"), FocusCalls(ctx)[^1]));
        Assert.Equal(2, FocusCalls(ctx).Count);
    }

    /// <summary>A throttled request is a failure the user must hear: it stays on the form with an assertive alert.</summary>
    [Fact]
    public async Task A_rate_limited_request_stays_on_the_form_with_an_assertive_error()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.TooManyRequests));
        var page = ctx.Render<ForgotPassword>();

        page.Find("input[type=email]").Input("someone@example.com");
        ButtonNamed(page, "Send reset link").Click();

        page.WaitForAssertion(() => Assert.Equal("alert", page.Find(".mud-alert").GetAttribute("role")));
        Assert.Equal("Reset your password", page.Find("h1").TextContent.Trim());
    }

    /// <summary>
    /// A link without a code opens on its dead-end panel, which has no live region announcing it: the heading taking
    /// focus on the very first render is the only signal, and the panel is an error, so it is assertive.
    /// </summary>
    [Fact]
    public async Task A_reset_link_without_a_code_opens_on_an_assertive_panel_whose_heading_takes_focus()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());

        var page = ctx.Render<ResetPassword>();

        Assert.Equal("Link incomplete", page.Find("h1").TextContent.Trim());
        Assert.Equal("alert", page.Find(".mud-alert").GetAttribute("role"));
        Assert.Equal("/forgot-password", page.Find("a.mud-button-root").GetAttribute("href"));
        Assert.Equal([page.Find("h1").GetAttribute("blazor:elementReference")!], FocusCalls(ctx));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "Password updated", "status")]
    [InlineData(HttpStatusCode.BadRequest, "Link no longer valid", "alert")]
    public async Task A_reset_outcome_carries_the_role_its_meaning_needs_and_takes_focus(
        HttpStatusCode status, string heading, string role)
    {
        var handler = new RecordingHttpHandler(_ => status == HttpStatusCode.OK
            ? new HttpResponseMessage(status)
            : RecordingHttpHandler.Problem("""{"errors":{"InvalidToken":["Invalid token."]}}""", status));
        await using var ctx = NewContext(handler);
        var page = RenderResetForm(ctx);

        FillResetForm(page);
        ButtonNamed(page, "Set new password").Click();

        page.WaitForAssertion(() => Assert.Equal(heading, page.Find("h1").TextContent.Trim()));
        Assert.Equal(role, page.Find(".mud-alert").GetAttribute("role"));
        Assert.Equal("/resetPassword", Assert.Single(handler.Requests).Path);
        Assert.Equal([page.Find("h1").GetAttribute("blazor:elementReference")!], FocusCalls(ctx));
    }

    // ── Input purpose and keyboard ───────────────────────────────────────────

    /// <summary>WCAG 1.3.5. A forgotten-password flow is the one most likely to be driven by a password manager.</summary>
    [Fact]
    public async Task Every_field_on_the_reset_pages_declares_its_input_purpose()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());

        var forgot = ctx.Render<ForgotPassword>();
        var reset = RenderResetForm(ctx);

        Assert.Equal(["email"], forgot.FindAll("input").Select(i => i.GetAttribute("autocomplete")));
        Assert.Equal(["email", "new-password", "new-password"], reset.FindAll("input").Select(i => i.GetAttribute("autocomplete")));
        Assert.Equal(["email", "password", "password"], reset.FindAll("input").Select(i => i.GetAttribute("type")));
    }

    /// <summary>MudTextField gets no native form submit in this pattern, so Enter is wired on every field.</summary>
    [Fact]
    public async Task Enter_in_any_field_submits_the_reset_pages()
    {
        var forgotHandler = new RecordingHttpHandler();
        await using (var ctx = NewContext(forgotHandler))
        {
            var forgot = ctx.Render<ForgotPassword>();
            forgot.Find("input[type=email]").Input("someone@example.com");
            forgot.Find("input[type=email]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
            forgot.WaitForAssertion(() => Assert.Equal("/forgotPassword", Assert.Single(forgotHandler.Requests).Path));
        }

        for (var field = 0; field < 3; field++)
        {
            var handler = new RecordingHttpHandler();
            await using var ctx = NewContext(handler);
            var reset = RenderResetForm(ctx);
            FillResetForm(reset);

            reset.FindAll("input")[field].KeyDown(new KeyboardEventArgs { Key = "Enter" });

            reset.WaitForAssertion(() => Assert.Equal("/resetPassword", Assert.Single(handler.Requests).Path));
        }
    }

    // ── One rule implementation, rendered everywhere a password is set ───────

    [Fact]
    public async Task Every_surface_that_sets_a_password_renders_the_shared_checklist()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());
        ctx.Services.AddSingleton(new Mock<ILegalApiClient>().Object);

        Assert.Single(ctx.Render<Register>().FindComponents<OdsPasswordRules>());
        Assert.Single(RenderResetForm(ctx).FindComponents<OdsPasswordRules>());
        Assert.Single(ctx.Render<OdsPasswordChangeForm>().FindComponents<OdsPasswordRules>());
    }

    /// <summary>
    /// Both change-password surfaces get the whole triad from the shared component (issue #406) and hand-roll no
    /// field of their own; <c>/account</c> once advertised Identity's six-character default while registration
    /// enforced sixteen.
    /// </summary>
    [Fact]
    public async Task The_two_change_password_surfaces_render_only_the_shared_triad()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());

        var account = ctx.Render<AccountPasswordSection>();
        var gate = ctx.Render<ChangePasswordRequiredPage>();

        Assert.Equal(3, account.FindComponent<OdsPasswordChangeForm>().FindAll("input").Count);
        Assert.Equal(3, account.FindAll("input").Count);
        Assert.Equal(3, gate.FindComponent<OdsPasswordChangeForm>().FindAll("input").Count);
        Assert.Equal(3, gate.FindAll("input").Count);

        Assert.DoesNotContain("At least 6 characters", account.Markup, StringComparison.Ordinal);
    }

    // ── The shared triad ─────────────────────────────────────────────────────

    /// <summary>
    /// WCAG 1.3.5 on the component rather than per surface. Rendering it also proves the first field's loose
    /// attributes and MudBlazor's captured <c>UserAttributes</c> never collide: Blazor throws at render time when a
    /// capture parameter is set explicitly alongside unmatched attributes, which once crashed both surfaces.
    /// </summary>
    [Fact]
    public async Task The_shared_triad_declares_every_fields_input_purpose()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());

        var form = ctx.Render<OdsPasswordChangeForm>(p => p.Add(f => f.DescribedBy, "why"));

        var inputs = form.FindAll("input");
        Assert.All(inputs, i => Assert.Equal("password", i.GetAttribute("type")));
        Assert.Equal(["current-password", "new-password", "new-password"], inputs.Select(i => i.GetAttribute("autocomplete")));
    }

    [Fact]
    public async Task The_shared_triad_announces_a_failure_assertively()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());

        var form = ctx.Render<OdsPasswordChangeForm>(p => p.Add(f => f.Error, "Incorrect password."));

        var alert = form.Find(".mud-alert");
        Assert.Equal("alert", alert.GetAttribute("role"));
        Assert.Contains("Incorrect password.", alert.TextContent, StringComparison.Ordinal);
    }

    /// <summary>
    /// /account hands the server's refusal to the shared triad, which announces it assertively; it once showed it in a
    /// polite role="status" banner of its own.
    /// </summary>
    [Fact]
    public async Task The_account_section_shows_a_server_refusal_in_the_triads_assertive_alert()
    {
        var handler = new RecordingHttpHandler(_ => RecordingHttpHandler.Problem(
            """{"title":"Refused","status":400,"detail":"Incorrect password."}""", HttpStatusCode.BadRequest));
        await using var ctx = NewContext(handler);
        var section = ctx.Render<AccountPasswordSection>();

        FillTriad(section.FindComponent<OdsPasswordChangeForm>(), "an-old-password", StrongPassword);
        section.Find("form").Submit();

        section.WaitForAssertion(() => Assert.Contains("Incorrect password.", section.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain(section.FindAll("[role=status]"), status => status.TextContent.Contains("Incorrect password.", StringComparison.Ordinal));
    }

    /// <summary>
    /// Identity accepts a change to the same password (it only rehashes). On the gate that would clear the block
    /// with the compromised password still live, so the form refuses it and flags the new-password field.
    /// </summary>
    [Fact]
    public async Task The_shared_triad_refuses_a_no_op_change()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());
        var submitted = new List<OdsPasswordChangeForm.PasswordChange>();
        var form = ctx.Render<OdsPasswordChangeForm>(p => p
            .Add(f => f.OnSubmit, EventCallback.Factory.Create<OdsPasswordChangeForm.PasswordChange>(this, submitted.Add)));

        FillTriad(form, StrongPassword, StrongPassword);

        Assert.True(form.Find("button[type=submit]").HasAttribute("disabled"));
        Assert.Equal("true", form.FindAll("input")[1].GetAttribute("aria-invalid"));
        form.Find("form").Submit();
        Assert.Empty(submitted);

        FillTriad(form, "an-old-password", StrongPassword);
        Assert.Equal("false", form.FindAll("input")[1].GetAttribute("aria-invalid"));
        Assert.False(form.Find("button[type=submit]").HasAttribute("disabled"));
        form.Find("form").Submit();
        Assert.Equal(new OdsPasswordChangeForm.PasswordChange("an-old-password", StrongPassword), Assert.Single(submitted));
    }

    // ── The forced-reset gate (issue #406) ───────────────────────────────────

    /// <summary>No rail, no module switcher: a forced credential change outranks everything, so no chrome offers a way around it.</summary>
    [Fact]
    public void The_gate_page_requires_sign_in_and_renders_under_the_nav_less_layout()
    {
        Assert.NotNull(typeof(ChangePasswordRequiredPage).GetCustomAttribute<AuthorizeAttribute>());
        Assert.Equal(typeof(OnboardingLayout), typeof(ChangePasswordRequiredPage).GetCustomAttribute<LayoutAttribute>()?.LayoutType);
    }

    /// <summary>A user who does not know their current password cannot complete the form, so the page lets them leave.</summary>
    [Fact]
    public async Task The_gate_page_offers_both_escape_hatches()
    {
        var handler = new RecordingHttpHandler();
        await using var ctx = NewContext(handler);
        var gate = ctx.Render<ChangePasswordRequiredPage>();

        Assert.Contains(gate.FindAll("a"), a => a.GetAttribute("href") == "/forgot-password");
        ButtonNamed(gate, "Sign out").Click();

        gate.WaitForAssertion(() => Assert.Equal("/logout", Assert.Single(handler.Requests).Path));
        Assert.EndsWith("/login", ctx.Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
    }

    /// <summary>
    /// WCAG 2.4.3: the user arrives by an involuntary redirect, so the heading takes focus once after the first render
    /// and never again however many re-renders typing causes.
    /// </summary>
    [Fact]
    public async Task The_gate_heading_takes_focus_exactly_once()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());

        var gate = ctx.Render<ChangePasswordRequiredPage>();
        var heading = gate.Find("h1");
        Assert.Equal("-1", heading.GetAttribute("tabindex"));
        var headingRef = heading.GetAttribute("blazor:elementReference")!;

        FillTriad(gate.FindComponent<OdsPasswordChangeForm>(), "an-old-password", StrongPassword);

        Assert.Equal([headingRef], FocusCalls(ctx).Where(id => id == headingRef));
    }

    /// <summary>
    /// WCAG 1.3.1: <c>aria-describedby</c> applies only to the element carrying it, so the explanation is associated
    /// with the first field rather than a role-less wrapper; and its copy is true of both causes that reach the gate
    /// (an admin reset, or the seeded bootstrap administrator), so it names no administrator.
    /// </summary>
    [Fact]
    public async Task The_gate_explanation_describes_the_first_field_and_claims_no_admin_cause()
    {
        await using var ctx = NewContext(new RecordingHttpHandler());
        var gate = ctx.Render<ChangePasswordRequiredPage>();

        var describedBy = gate.FindAll("input")[0].GetAttribute("aria-describedby");
        Assert.False(string.IsNullOrEmpty(describedBy));
        var explanation = gate.Find($"#{describedBy}");
        Assert.Contains("choose a new password", explanation.TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("administrator", explanation.TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(gate.FindAll("div[aria-describedby]"));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static BunitContext NewContext(RecordingHttpHandler handler)
    {
        var ctx = new BunitContext();
        ctx.UseInteractivity(false);
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(sp => new AuthApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, new AntiforgeryTokenStore(sp)));
        return ctx;
    }

    private static IRenderedComponent<ResetPassword> RenderResetForm(BunitContext ctx)
    {
        ctx.Services.GetRequiredService<NavigationManager>().NavigateTo("/reset-password?code=c0de");
        return ctx.Render<ResetPassword>();
    }

    private static void FillResetForm(IRenderedComponent<ResetPassword> page)
    {
        var inputs = page.FindAll("input");
        inputs[0].Input("someone@example.com");
        page.FindAll("input")[1].Input(StrongPassword);
        page.FindAll("input")[2].Input(StrongPassword);
    }

    private static void FillTriad(IRenderedComponent<OdsPasswordChangeForm> form, string current, string next)
    {
        form.FindAll("input")[0].Input(current);
        form.FindAll("input")[1].Input(next);
        form.FindAll("input")[2].Input(next);
    }

    private static IElement ButtonNamed<T>(IRenderedComponent<T> cut, string label) where T : IComponent =>
        cut.FindAll("button").First(b => b.TextContent.Trim() == label);

    private static List<string> FocusCalls(BunitContext ctx) =>
        ctx.JSInterop.Invocations
            .Where(i => i.Identifier.EndsWith("domWrapper.focus", StringComparison.Ordinal))
            .Select(i => ((ElementReference)i.Arguments[0]!).Id)
            .ToList();
}
