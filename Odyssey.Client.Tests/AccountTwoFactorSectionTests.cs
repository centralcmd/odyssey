using System.Net;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using Odyssey.ApiClient.Auth;
using Odyssey.Client.Pages;
using Odyssey.Client.Services;
using Odyssey.Testing.Http;
using Xunit;
using Status = Odyssey.Client.Pages.Account.AccountTwoFactorSection.TwoFactorStatus;
using Odyssey.Client.Pages.Account;

namespace Odyssey.Client.Tests;

/// <summary>
/// The /account two-factor section (issue #728 §4): the setup wizard (scan → verify → save codes), a rejected code, the
/// recovery-code regeneration and turning 2FA off. The API side is <c>TwoFactorAuthenticationTests</c>; here the
/// boundary is the HTTP transport under the real <see cref="AuthApiClient"/>, so each step is pinned to the
/// <c>POST manage/2fa</c> body it sends.
/// </summary>
public class AccountTwoFactorSectionTests
{
    private const string SharedKey = "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP";

    static AccountTwoFactorSectionTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private readonly List<Status> published = [];

    [Fact]
    public void With_two_factor_off_the_landing_offers_setup_and_sends_nothing()
    {
        var (cut, handler) = Render(new Status(false, 0, SharedKey));

        Assert.Contains("Two-factor is off", cut.Markup, StringComparison.Ordinal);
        Assert.Contains(cut.FindAll("button"), b => b.TextContent.Contains("Set up two-factor", StringComparison.Ordinal));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Setup_without_a_key_reads_the_status_first_then_shows_the_qr_and_the_masked_key()
    {
        var (cut, handler) = Render(new Status(false, 0, string.Empty),
            _ => Answer(new AuthApiClient.TwoFactorStatus(SharedKey, 0, null, false, false)));

        Click(cut, "Set up two-factor");

        cut.WaitForAssertion(() => Assert.Contains("Set up authenticator app", cut.Markup, StringComparison.Ordinal));
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/manage/2fa", request.Path);
        Assert.Equal("{}", request.Body);
        Assert.StartsWith("data:image/png;base64,", cut.Find("img[alt='Two-factor setup QR code']").GetAttribute("src"), StringComparison.Ordinal);
        Assert.DoesNotContain(SharedKey[..4], cut.Find("code.acc-key").TextContent, StringComparison.Ordinal);
        Assert.Equal(SharedKey, Assert.Single(published).SharedKey);

        Click(cut, "Show key");
        Assert.Equal("JBSW Y3DP EHPK 3PXP JBSW Y3DP EHPK 3PXP", cut.Find("code.acc-key").TextContent);
    }

    [Fact]
    public void A_verified_code_enables_two_factor_and_shows_the_recovery_codes_once()
    {
        var (cut, handler) = Render(new Status(false, 0, SharedKey),
            _ => Answer(new AuthApiClient.TwoFactorStatus(SharedKey, 10, ["aaaa-1111", "bbbb-2222"], true, false)));
        Click(cut, "Set up two-factor");
        Assert.Empty(handler.Requests);

        var verify = Button(cut, "Verify & enable");
        Assert.True(verify.HasAttribute("disabled"));
        cut.Find(".acc-code-field input").Input("123456");
        Click(cut, "Verify & enable");

        cut.WaitForAssertion(() => Assert.Contains("Save your recovery codes", cut.Markup, StringComparison.Ordinal));
        using (var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body!))
        {
            Assert.True(body.RootElement.GetProperty("enable").GetBoolean());
            Assert.Equal("123456", body.RootElement.GetProperty("twoFactorCode").GetString());
            Assert.True(body.RootElement.GetProperty("resetRecoveryCodes").GetBoolean());
        }

        Assert.Equal(["aaaa-1111", "bbbb-2222"], cut.FindAll(".acc-rc").Select(rc => rc.TextContent));
        Assert.Equal(new Status(true, 10, SharedKey), Assert.Single(published));

        Click(cut, "I've saved my codes");
        Assert.Contains("Two-factor is on", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".acc-rc"));
    }

    [Fact]
    public void A_rejected_code_keeps_the_verify_step_with_its_error_and_publishes_nothing()
    {
        var (cut, handler) = Render(new Status(false, 0, SharedKey), _ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        Click(cut, "Set up two-factor");

        cut.Find(".acc-code-field input").Input("654321");
        Click(cut, "Verify & enable");

        cut.WaitForAssertion(() => Assert.Contains("Enter all 6 digits from your authenticator app.", cut.Markup, StringComparison.Ordinal));
        Assert.Single(handler.Requests);
        Assert.Contains("Set up authenticator app", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(published);
    }

    [Fact]
    public void Regenerating_asks_first_then_replaces_the_codes_and_the_count()
    {
        var (cut, handler) = Render(new Status(true, 3, SharedKey),
            _ => Answer(new AuthApiClient.TwoFactorStatus(SharedKey, 10, ["cccc-3333"], true, false)));
        Assert.Contains("Two-factor is on", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("3 recovery codes remaining", cut.Markup, StringComparison.Ordinal);

        Click(cut, "Generate new recovery codes");
        Assert.Empty(handler.Requests);
        Assert.Contains("Your current 3 codes will stop working immediately.", cut.Markup, StringComparison.Ordinal);
        Click(cut, "Yes, regenerate");

        cut.WaitForAssertion(() => Assert.Contains("New recovery codes generated.", cut.Markup, StringComparison.Ordinal));
        using (var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body!))
        {
            Assert.True(body.RootElement.GetProperty("resetRecoveryCodes").GetBoolean());
        }

        Assert.Equal(["cccc-3333"], cut.FindAll(".acc-rc").Select(rc => rc.TextContent));
        Assert.Equal(new Status(true, 10, SharedKey), Assert.Single(published));
    }

    [Fact]
    public void Turning_off_needs_the_typed_phrase_then_returns_to_the_off_landing()
    {
        var (cut, handler) = Render(new Status(true, 8, SharedKey),
            _ => Answer(new AuthApiClient.TwoFactorStatus(SharedKey, 0, null, false, false)));

        Click(cut, "Turn off");
        var confirm = Button(cut, "Turn off 2FA");
        Assert.True(confirm.HasAttribute("disabled"));
        cut.Find(".acc-disable-field input").Input("disable");
        Assert.False(Button(cut, "Turn off 2FA").HasAttribute("disabled"));
        Click(cut, "Turn off 2FA");

        cut.WaitForAssertion(() => Assert.Contains("Two-factor is off", cut.Markup, StringComparison.Ordinal));
        using (var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body!))
        {
            Assert.False(body.RootElement.GetProperty("enable").GetBoolean());
        }

        Assert.Equal(new Status(false, 0, SharedKey), Assert.Single(published));
    }

    [Fact]
    public void A_failed_turn_off_keeps_two_factor_on()
    {
        var (cut, _) = Render(new Status(true, 8, SharedKey), _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        Click(cut, "Turn off");
        cut.Find(".acc-disable-field input").Input("DISABLE");
        Click(cut, "Turn off 2FA");

        cut.WaitForAssertion(() => Assert.Contains("Two-factor is on", cut.Markup, StringComparison.Ordinal));
        Assert.Empty(published);
    }

    private (IRenderedComponent<AccountTwoFactorSection> Cut, RecordingHttpHandler Handler) Render(
        Status status, Func<HttpRequestMessage, HttpResponseMessage>? respond = null)
    {
        var handler = respond is null ? new RecordingHttpHandler() : new RecordingHttpHandler(respond);
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(Mock.Of<IClipboardService>());
        ctx.Services.AddSingleton(sp => new AuthApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, new AntiforgeryTokenStore(sp)));
        ctx.UseInteractivity();

        var cut = ctx.Render<AccountTwoFactorSection>(parameters => parameters
            .Add(p => p.Email, "owner@example.com")
            .Add(p => p.Status, status)
            .Add(p => p.StatusChanged, EventCallback.Factory.Create<Status>(this, published.Add)));
        return (cut, handler);
    }

    private static HttpResponseMessage Answer(AuthApiClient.TwoFactorStatus status) =>
        RecordingHttpHandler.Json(JsonSerializer.Serialize(status, JsonSerializerOptions.Web));

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<AccountTwoFactorSection> cut, string label) =>
        cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith(label, StringComparison.Ordinal));

    private static void Click(IRenderedComponent<AccountTwoFactorSection> cut, string label) => Button(cut, label).Click();
}
