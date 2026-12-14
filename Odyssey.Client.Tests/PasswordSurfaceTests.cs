using System.Net;
using System.Reflection;
using System.Text;
using Bunit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient.Auth;
using Odyssey.Client.Auth;
using Odyssey.Client.Components;
using Odyssey.Client.Layout;
using Odyssey.Client.Pages.Account;
using Odyssey.Client.Pages.Auth;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The password surfaces (issues #405, #406), rendered against a recorded HTTP handler: the forgot- and
/// reset-password pages, the shared current → new → confirm triad (<see cref="OdsPasswordChangeForm"/>), the
/// <c>/account</c> section and the forced-reset gate that render it. Each defect these guard compiles and looks right
/// to anyone not reading the accessibility tree: an outcome announced politely, focus falling to <c>&lt;body&gt;</c> on
/// a phase swap, a field with no input purpose, a gate with no way out. The client-wide rules (one checklist, one
/// minimum length, the server's length) stay in <see cref="PasswordSurfaceSourceTests"/>.
/// </summary>
public class PasswordSurfaceTests
{
    private const string Strong = "Correct-Horse-9-Battery";

    // ── The entry point and the page contract ────────────────────────────────

    /// <summary>Without this the whole feature is unreachable: a user who has forgotten their password has no other way in.</summary>
    [Fact]
    public async Task The_login_page_links_to_the_forgot_password_page()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.Unauthorized));

        var login = ctx.Render<Login>();

        Assert.NotNull(login.Find("a[href='/forgot-password']"));
    }

    [Theory]
    [InlineData(typeof(ForgotPassword))]
    [InlineData(typeof(ResetPassword))]
    public void Both_reset_pages_are_anonymous_and_use_the_auth_layout(Type page)
    {
        Assert.NotNull(page.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Equal(typeof(AuthLayout), page.GetCustomAttribute<LayoutAttribute>()?.LayoutType);
    }

    /// <summary>No rail, no module switcher, no command palette: a forced credential change outranks everything.</summary>
    [Fact]
    public void The_gate_page_is_signed_in_only_under_the_nav_less_layout()
    {
        Assert.NotNull(typeof(ChangePasswordRequiredPage).GetCustomAttribute<AuthorizeAttribute>());
        Assert.Equal(typeof(OnboardingLayout), typeof(ChangePasswordRequiredPage).GetCustomAttribute<LayoutAttribute>()?.LayoutType);
    }

    // ── /forgot-password ─────────────────────────────────────────────────────

    /// <summary>
    /// Enter submits (MudTextField has no native form submit here); the Sent panel is a success OdsAlert, so its
    /// live role is derived, never hand-rolled. Each phase swap moves focus to the new panel's heading — "Send again"
    /// unmounts the button just pressed, so the Request heading has to take it back (WCAG 2.4.3). The first render
    /// takes no focus.
    /// </summary>
    [Fact]
    public async Task Forgot_password_submits_on_enter_and_moves_focus_on_every_phase_swap()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.OK));
        var handler = Handler(ctx);
        var page = ctx.Render<ForgotPassword>();
        Assert.Empty(FocusCalls(ctx));

        var email = page.Find("input[type=email]");
        Assert.Equal("email", email.GetAttribute("autocomplete"));
        await page.InvokeAsync(() => email.Input("kari@example.test"));
        await page.InvokeAsync(() => page.Find("input[type=email]").KeyDown(new KeyboardEventArgs { Key = "Enter" }));

        Assert.Equal("/forgotPassword", handler.LastPath);
        page.WaitForAssertion(() => Assert.Equal("Check your email", page.Find("h1").TextContent.Trim()));
        Assert.Equal(Severity.Success, Assert.Single(page.FindComponents<OdsAlert>()).Instance.Severity);
        Assert.Equal("-1", page.Find("h1").GetAttribute("tabindex"));
        page.WaitForAssertion(() => Assert.Single(FocusCalls(ctx)));

        await page.InvokeAsync(() => page.FindAll("button").Single(b => b.TextContent.Contains("Send again", StringComparison.Ordinal)).Click());
        page.WaitForAssertion(() => Assert.Equal("Reset your password", page.Find("h1").TextContent.Trim()));
        Assert.Equal("-1", page.Find("h1").GetAttribute("tabindex"));
        page.WaitForAssertion(() => Assert.Equal(2, FocusCalls(ctx).Count));
    }

    [Fact]
    public async Task A_rate_limited_request_stays_on_the_form_with_an_assertive_error()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.TooManyRequests));
        var page = ctx.Render<ForgotPassword>();

        await page.InvokeAsync(() => page.Find("input[type=email]").Input("kari@example.test"));
        await page.InvokeAsync(() => page.Find("input[type=email]").KeyDown(new KeyboardEventArgs { Key = "Enter" }));

        page.WaitForAssertion(() => Assert.Equal(Severity.Error, Assert.Single(page.FindComponents<OdsAlert>()).Instance.Severity));
        Assert.NotNull(page.Find("[role=alert]"));
        Assert.Equal("Reset your password", page.Find("h1").TextContent.Trim());
    }

    // ── /reset-password ──────────────────────────────────────────────────────

    /// <summary>
    /// A link with no code opens on the InvalidLink panel, an error, and that panel takes focus on the FIRST
    /// render: there is no live region to announce it otherwise, so a sentinel that defaulted to InvalidLink would
    /// silently skip it.
    /// </summary>
    [Fact]
    public async Task An_incomplete_reset_link_opens_on_an_error_panel_that_takes_focus()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.OK));

        var page = ctx.Render<ResetPassword>();

        Assert.Equal("Link incomplete", page.Find("h1").TextContent.Trim());
        Assert.Equal(Severity.Error, Assert.Single(page.FindComponents<OdsAlert>()).Instance.Severity);
        page.WaitForAssertion(() => Assert.Single(FocusCalls(ctx)));
    }

    [Fact]
    public async Task The_reset_form_declares_its_input_purposes_renders_the_checklist_and_submits_on_enter()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.OK));
        var handler = Handler(ctx);
        ctx.Services.GetRequiredService<NavigationManager>().NavigateTo("/reset-password?code=abc");

        var page = ctx.Render<ResetPassword>();

        Assert.Equal("email", page.Find("input[type=email]").GetAttribute("autocomplete"));
        var passwords = page.FindAll("input[type=password]");
        Assert.Equal(2, passwords.Count);
        Assert.All(passwords, p => Assert.Equal("new-password", p.GetAttribute("autocomplete")));
        Assert.NotNull(page.FindComponent<OdsPasswordRules>());

        await page.InvokeAsync(() => page.Find("input[type=email]").Input("kari@example.test"));
        await page.InvokeAsync(() => page.FindAll("input[type=password]")[0].Input(Strong));
        await page.InvokeAsync(() => page.FindAll("input[type=password]")[1].Input(Strong));
        await page.InvokeAsync(() => page.FindAll("input[type=password]")[1].KeyDown(new KeyboardEventArgs { Key = "Enter" }));

        Assert.Equal("/resetPassword", handler.LastPath);
        page.WaitForAssertion(() => Assert.Equal("Password updated", page.Find("h1").TextContent.Trim()));
        Assert.Equal(Severity.Success, Assert.Single(page.FindComponents<OdsAlert>()).Instance.Severity);
        page.WaitForAssertion(() => Assert.Single(FocusCalls(ctx)));
    }

    /// <summary>A spent link is the one outcome that retires the form, and it is an error, so it is announced assertively.</summary>
    [Fact]
    public async Task A_spent_reset_link_is_an_error_panel()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{\"status\":400,\"errors\":{\"InvalidToken\":[\"Invalid token.\"]}}", Encoding.UTF8, "application/problem+json"),
        }));
        ctx.Services.GetRequiredService<NavigationManager>().NavigateTo("/reset-password?code=abc");
        var page = ctx.Render<ResetPassword>();

        await page.InvokeAsync(() => page.Find("input[type=email]").Input("kari@example.test"));
        await page.InvokeAsync(() => page.FindAll("input[type=password]")[0].Input(Strong));
        await page.InvokeAsync(() => page.FindAll("input[type=password]")[1].Input(Strong));
        await page.InvokeAsync(() => page.FindAll("input[type=password]")[1].KeyDown(new KeyboardEventArgs { Key = "Enter" }));

        page.WaitForAssertion(() => Assert.Equal("Link no longer valid", page.Find("h1").TextContent.Trim()));
        Assert.NotNull(page.Find("[role=alert]"));
    }

    [Fact]
    public async Task Registration_renders_the_shared_checklist()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.OK));
        ctx.Services.AddSingleton(new Moq.Mock<Odyssey.ApiClient.Resources.ILegalApiClient>().Object);

        Assert.NotNull(ctx.Render<Register>().FindComponent<OdsPasswordRules>());
    }

    // ── The shared triad ─────────────────────────────────────────────────────

    /// <summary>
    /// WCAG 1.3.5 on the component rather than per surface. Rendering it at all is also the guard for the crash
    /// a loose attribute beside an explicit UserAttributes binding caused on both surfaces.
    /// </summary>
    [Fact]
    public async Task The_shared_triad_declares_every_fields_input_purpose_and_describes_its_first_field()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.OK));

        var form = ctx.Render<OdsPasswordChangeForm>(p => p.Add(f => f.DescribedBy, "why"));

        var fields = form.FindAll("input[type=password]");
        Assert.Equal(["current-password", "new-password", "new-password"], fields.Select(f => f.GetAttribute("autocomplete")));
        Assert.Equal("why", fields[0].GetAttribute("aria-describedby"));
        Assert.NotNull(form.FindComponent<OdsPasswordRules>());
    }

    /// <summary>
    /// Identity accepts a change to the same password (it just rehashes), so the form refuses it and says why
    /// rather than submitting into a predictable 400 — on the gate page it is the difference between a rotation and
    /// clearing the block with the compromised password still live.
    /// </summary>
    [Fact]
    public async Task The_shared_triad_refuses_a_no_op_change_and_submits_a_real_one()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.OK));
        OdsPasswordChangeForm.PasswordChange? submitted = null;
        var form = ctx.Render<OdsPasswordChangeForm>(p => p.Add(f => f.OnSubmit, change => submitted = change));

        await FillAsync(form, current: Strong, next: Strong);
        Assert.Equal("true", form.FindAll("input[type=password]")[1].GetAttribute("aria-invalid"));
        Assert.True(form.Find("button[type=submit]").HasAttribute("disabled"));
        await form.InvokeAsync(() => form.Find("form").Submit());
        Assert.Null(submitted);

        await FillAsync(form, current: "Old-Password-12345", next: Strong);
        Assert.False(form.Find("button[type=submit]").HasAttribute("disabled"));
        await form.InvokeAsync(() => form.Find("form").Submit());
        Assert.Equal(new OdsPasswordChangeForm.PasswordChange("Old-Password-12345", Strong), submitted);
    }

    [Fact]
    public async Task The_shared_triads_failure_is_announced_assertively()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.OK));

        var form = ctx.Render<OdsPasswordChangeForm>(p => p.Add(f => f.Error, "Incorrect password."));

        Assert.Contains("Incorrect password.", form.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Empty(form.FindAll("[role=status]"));
    }

    // ── /account and the gate ────────────────────────────────────────────────

    /// <summary>
    /// /account renders the shared triad and nothing hand-rolled beside it, so the checklist it shows is the
    /// server's rule (it once advertised "At least 6 characters" while registration enforced 16), and a refusal is
    /// an assertive alert rather than the old polite role="status" banner.
    /// </summary>
    [Fact]
    public async Task The_account_section_renders_the_shared_triad_and_announces_a_refusal_assertively()
    {
        await using var ctx = NewContext(Problem("Incorrect password."));
        var section = ctx.Render<AccountPasswordSection>();

        var form = section.FindComponent<OdsPasswordChangeForm>();
        Assert.Equal(section.FindAll("input").Count, form.FindAll("input").Count);
        Assert.Contains($"At least {PasswordPolicy.MinLength} characters", section.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("At least 6 characters", section.Markup, StringComparison.Ordinal);

        await FillAsync(form, current: "Old-Password-12345", next: Strong);
        await section.InvokeAsync(() => section.Find("form").Submit());

        section.WaitForAssertion(() => Assert.Contains("Incorrect password.", section.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain(section.FindAll("[role=status]"), status => status.TextContent.Contains("Incorrect password.", StringComparison.Ordinal));
    }

    /// <summary>
    /// The user arrives by an involuntary redirect, so the heading takes focus once, and only once however often
    /// typing re-renders the form. The explanation is on the first field (a wrapping div's aria-describedby associates
    /// nothing), is true of both causes (an admin reset and the seeded bootstrap administrator), and the page renders
    /// the shared triad alone.
    /// </summary>
    [Fact]
    public async Task The_gate_focuses_its_heading_once_and_describes_its_first_field()
    {
        await using var ctx = NewContext(Problem("Incorrect password."));
        var page = ctx.Render<ChangePasswordRequiredPage>();

        var heading = page.Find("h1");
        Assert.Equal("-1", heading.GetAttribute("tabindex"));
        page.WaitForAssertion(() => Assert.Contains(ComponentState.Get<ElementReference>(page.Instance, "_headingRef").Id, FocusCalls(ctx)));
        var focusesAfterFirstRender = FocusCalls(ctx).Count;

        // A refused submit re-renders the page itself (its error banner); the heading is not focused again.
        await FillAsync(page.FindComponent<OdsPasswordChangeForm>(), current: "Old-Password-12345", next: Strong);
        await page.InvokeAsync(() => page.Find("form").Submit());
        page.WaitForAssertion(() => Assert.Contains("Incorrect password.", page.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Equal(focusesAfterFirstRender, FocusCalls(ctx).Count);

        var explanation = page.Find("#cpr-explanation");
        Assert.Equal("cpr-explanation", page.FindAll("input[type=password]")[0].GetAttribute("aria-describedby"));
        Assert.DoesNotContain("administrator", explanation.TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(page.FindAll("input").Count, page.FindComponent<OdsPasswordChangeForm>().FindAll("input").Count);
    }

    /// <summary>A user who does not know their current password cannot complete the form, so the page lets them leave.</summary>
    [Fact]
    public async Task The_gate_offers_forgot_password_and_a_sign_out_that_logs_out()
    {
        await using var ctx = NewContext(new RecordingHttpHandler(HttpStatusCode.OK));
        var handler = Handler(ctx);
        var page = ctx.Render<ChangePasswordRequiredPage>();

        Assert.NotNull(page.Find("a[href='/forgot-password']"));

        await page.InvokeAsync(() => page.FindAll("button").Single(b => b.TextContent.Contains("Sign out", StringComparison.Ordinal)).Click());

        Assert.Equal("/logout", handler.LastPath);
        Assert.EndsWith("/login", ctx.Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static RecordingHttpHandler Problem(string detail) => new(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
    {
        Content = new StringContent($"{{\"status\":400,\"detail\":\"{detail}\"}}", Encoding.UTF8, "application/problem+json"),
    });

    private static BunitContext NewContext(RecordingHttpHandler handler)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(handler);
        ctx.Services.AddSingleton(sp => new AuthApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, new AntiforgeryTokenStore(sp)));
        ctx.Services.AddSingleton<CookieAuthenticationStateProvider>();
        return ctx;
    }

    private static RecordingHttpHandler Handler(BunitContext ctx) => ctx.Services.GetRequiredService<RecordingHttpHandler>();

    private static async Task FillAsync(IRenderedComponent<OdsPasswordChangeForm> form, string current, string next)
    {
        await form.InvokeAsync(() => form.FindAll("input[type=password]")[0].Input(current));
        await form.InvokeAsync(() => form.FindAll("input[type=password]")[1].Input(next));
        await form.InvokeAsync(() => form.FindAll("input[type=password]")[2].Input(next));
    }

    /// <summary>Ids of the elements <c>ElementReference.FocusAsync</c> was called on, in order.</summary>
    private static List<string> FocusCalls(BunitContext ctx) =>
        ctx.JSInterop.Invocations
            .Where(i => i.Identifier.EndsWith("domWrapper.focus", StringComparison.Ordinal))
            .Select(i => ((ElementReference)i.Arguments[0]!).Id)
            .ToList();
}
