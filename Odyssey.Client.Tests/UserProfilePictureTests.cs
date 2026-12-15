using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Auth;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Account;
using Odyssey.Client.Pages.Admin;
using Odyssey.Client.Services;
using Odyssey.Dtos.Application;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The user profile picture's surfaces (issue #94 §3), rendered: the <c>/users</c> mark, the overlay field,
/// the <c>/account</c> control and the page header. The defects these catch render plausibly — a page-level
/// failed flag blanks every row only once one image 404s, a decorative image with a descriptive alt reads twice
/// — so each test drives the state that exposes them. The scoped-CSS checks and the URL scan stay source lints in
/// <see cref="UserProfilePictureSurfaceTests"/> (bUnit evaluates no stylesheet).
/// </summary>
public sealed class UserProfilePictureTests : IAsyncDisposable
{
    static UserProfilePictureTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private readonly BunitContext ctx = PageTestContext.Create();
    private readonly Mock<IProfileApiClient> profile = new();

    public UserProfilePictureTests()
    {
        profile.Setup(p => p.ImageUrl(It.IsAny<string>(), It.IsAny<Guid>()))
            .Returns((string id, Guid v) => $"http://localhost/api/profile-images/{id}?v={v}");
        profile.Setup(p => p.DeleteImageAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        ctx.Services.AddSingleton(profile.Object);
        var limits = new Mock<IUploadLimitsCache>();
        limits.Setup(l => l.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(UploadLimitsCache.Fallback);
        ctx.Services.AddSingleton(limits.Object);
        ctx.Services.AddSingleton(sp => new AuthApiClient(
            new HttpClient(new RecordingHttpHandler()) { BaseAddress = new Uri("http://localhost/") }, new AntiforgeryTokenStore(sp)));
    }

    public async ValueTask DisposeAsync() => await ctx.DisposeAsync();

    private static ExistingUser User(Guid? version, string id = "u-1") => new()
    {
        Id = id,
        UserName = "kari",
        DisplayName = "Kari Nordmann",
        Email = "kari@example.com",
        Role = "User",
        ProfileImageVersion = version,
    };

    private IRenderedComponent<UserProfileMark> Mark(ExistingUser user, bool canRead = true, string alt = "") =>
        ctx.Render<UserProfileMark>(p => p.Add(m => m.User, user).Add(m => m.CanReadProfileImages, canRead).Add(m => m.Alt, alt));

    // ── The /users mark: presence is the token, and both halves of "renderable" ───────────────────

    [Fact]
    public void The_mark_requests_an_image_only_for_a_token_the_caller_may_read()
    {
        var version = Guid.NewGuid();

        Assert.Equal($"http://localhost/api/profile-images/u-1?v={version}", Mark(User(version)).Find("img").GetAttribute("src"));
        Assert.Empty(Mark(User(null)).FindAll("img"));
        Assert.Empty(Mark(User(version), canRead: false).FindAll("img"));
    }

    /// <summary>
    /// The role tint travels as values: the tints were declared in the page's scoped CSS, which does not cross
    /// into the mark, so a class would render the default neutral monogram on every row.
    /// </summary>
    [Fact]
    public void The_monogram_carries_its_role_tint_as_values()
    {
        var mark = Mark(User(null));

        var avatar = mark.FindComponent<OdsAvatar>().Instance;
        Assert.Equal(UserDisplay.AvatarBg("User"), avatar.Bg);
        Assert.Equal(UserDisplay.AvatarFg("User"), avatar.Fg);
    }

    /// <summary>
    /// The failed state is per mark and keyed on the token: one failure blanks only its own row, an unrelated
    /// re-render does not retry an image that is gone, and a replace does. And a failure surfaces nothing.
    /// </summary>
    [Fact]
    public void A_failed_image_falls_back_for_its_own_mark_only_until_the_token_changes()
    {
        var version = Guid.NewGuid();
        var failing = Mark(User(version));
        var other = Mark(User(Guid.NewGuid(), "u-2"));

        failing.Find("img").TriggerEvent("onerror", new Microsoft.AspNetCore.Components.Web.ErrorEventArgs());

        Assert.Empty(failing.FindAll("img"));
        Assert.NotNull(other.Find("img"));
        Assert.Empty(failing.FindAll("[role=alert]"));
        Assert.DoesNotContain("broken_image", failing.Markup, StringComparison.Ordinal);
        Assert.Empty(ctx.Services.GetRequiredService<ISnackbar>().ShownSnackbars);

        failing.Render(p => p.Add(m => m.User, User(version)));
        Assert.Empty(failing.FindAll("img"));

        failing.Render(p => p.Add(m => m.User, User(Guid.NewGuid())));
        Assert.NotNull(failing.Find("img"));
    }

    /// <summary>
    /// The detail panel's neighbour is a mono user id, not a name, so there the image carries the subject's
    /// display name (a list row passes "" because the adjacent cell names the person).
    /// </summary>
    [Fact]
    public void The_detail_panel_names_its_image_after_the_subject()
    {
        var panel = ctx.Render<UserDetailPanel>(p => p.Add(d => d.User, User(Guid.NewGuid())).Add(d => d.CanReadProfileImages, true));

        Assert.Equal("Kari Nordmann", panel.Find(".usr-detail-identity img").GetAttribute("alt"));
    }

    /// <summary>
    /// A <c>/users</c> row's mark is decorative: the name cell beside it identifies the person, so a named mark
    /// would announce them twice. The page is rendered with its rows through the same harness as
    /// <see cref="UsersRowDisclosureTests"/>.
    /// </summary>
    [Fact]
    public async Task A_users_row_mark_is_decorative()
    {
        var (users, page) = UsersRowDisclosureTests.RenderUsers();
        await using var _ = users;

        var marks = page.FindComponents<UserProfileMark>();
        Assert.Equal(UsersRowDisclosureTests.People.Length, marks.Count);
        Assert.All(marks, mark =>
        {
            Assert.Equal(string.Empty, mark.Instance.Alt);
            var avatar = mark.Find(".odc-avatar");
            Assert.Equal("true", avatar.GetAttribute("aria-hidden"));
            Assert.Null(avatar.GetAttribute("aria-label"));
            Assert.Null(avatar.GetAttribute("role"));
        });
    }

    // ── The overlay field ──────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<OdsProfilePictureField> Field(bool disabled, string? reason, Guid? version = null) =>
        ctx.Render<OdsProfilePictureField>(p => p
            .Add(f => f.Variant, OdsProfilePictureVariant.Overlay)
            .Add(f => f.Version, version)
            .Add(f => f.Src, version is null ? null : "http://localhost/img")
            .Add(f => f.Initials, "KN")
            .Add(f => f.Disabled, disabled)
            .Add(f => f.DisabledReason, reason));

    /// <summary>
    /// Disabled, the overlay renders no badge and no buttons, so the reason renders beside the mark and is
    /// programmatically related to it — by a per-instance id, and only when there is a reason to point at.
    /// </summary>
    [Fact]
    public void The_overlay_explains_its_disabled_state_at_the_mark()
    {
        var first = Field(disabled: true, reason: "Reload the page in a minute.");
        var second = Field(disabled: true, reason: "Reload the page in a minute.");

        var note = first.Find(".odc-picedit-note");
        Assert.Contains("Reload the page in a minute.", note.TextContent, StringComparison.Ordinal);
        Assert.Equal(note.Id, first.Find(".odc-picedit").GetAttribute("aria-describedby"));
        Assert.NotEqual(note.Id, second.Find(".odc-picedit-note").Id);

        Assert.Null(Field(disabled: true, reason: null).Find(".odc-picedit").GetAttribute("aria-describedby"));
        Assert.Null(Field(disabled: false, reason: "x").Find(".odc-picedit").GetAttribute("aria-describedby"));
    }

    /// <summary>The preview is the lg size step in both states; the field owns no announcer and no dialog.</summary>
    [Fact]
    public void The_field_renders_the_lg_step_and_owns_no_announcer_or_dialog()
    {
        foreach (var field in new[] { Field(false, null), Field(false, null, Guid.NewGuid()) })
        {
            Assert.All(field.FindComponents<OdsAvatar>(), a => Assert.Equal(OdsSize.Lg, a.Instance.Size));
            Assert.Empty(field.FindComponents<OdsLiveAnnouncer>());
            Assert.Empty(field.FindComponents<OdsFormDialog>());
        }

        var failed = Field(false, null, Guid.NewGuid());
        failed.Find("img").TriggerEvent("onerror", new Microsoft.AspNetCore.Components.Web.ErrorEventArgs());
        Assert.Empty(failed.FindAll("img"));
        Assert.Empty(failed.FindAll("[role=alert]"));
    }

    // ── /account ───────────────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<AccountProfileSection> Section(bool canRead, Guid? version, List<ProfileDto>? raised = null) =>
        ctx.Render<AccountProfileSection>(p => p
            .Add(s => s.Profile, new ProfileDto { FirstName = "Kari", LastName = "Nordmann", ProfileImageVersion = version })
            .Add(s => s.UserId, "u-1")
            .Add(s => s.CanReadProfileImages, canRead)
            .Add(s => s.ProfileChanged, (ProfileDto dto) => raised?.Add(dto)));

    /// <summary>
    /// A session predating the read claim would upload, get a 200 and see nothing, so the control is disabled
    /// with a reason that says how it clears — a reload, never a sign-out.
    /// </summary>
    [Fact]
    public void The_pre_claim_window_disables_the_control_and_says_how_to_clear_it()
    {
        var section = Section(canRead: false, Guid.NewGuid());

        var field = section.FindComponent<OdsProfilePictureField>();
        Assert.Contains("disabled", section.Find(".odc-picedit").ClassList);
        var note = section.Find(".odc-picedit-note").TextContent;
        Assert.Contains("Reload the page in a minute", note, StringComparison.Ordinal);
        Assert.DoesNotContain("Sign out", note, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(section.FindAll(".acc-picture-meta"));
        Assert.NotNull(field);
    }

    [Fact]
    public void The_account_picture_is_the_subject_of_its_controls_and_carries_a_descriptive_alt()
    {
        var section = Section(canRead: true, Guid.NewGuid());

        Assert.Equal("Your profile picture", section.Find(".acc-profile-preview img").GetAttribute("alt"));
    }

    /// <summary>
    /// The account monogram keeps the page's <i>soft</i> tint, not the avatar's solid primary fill. It travels into
    /// the field as values: the page's scoped CSS does not cross the component boundary, so a class would render
    /// the default and change the monogram's 4.5:1 pairing with nothing failing.
    /// </summary>
    [Fact]
    public void The_account_monogram_carries_the_pages_soft_tint_as_values()
    {
        var section = Section(canRead: true, version: null);

        var avatar = section.FindComponent<OdsProfilePictureField>().FindComponent<OdsAvatar>();
        Assert.Equal("color-mix(in srgb, var(--mud-palette-primary) 14%, transparent)", avatar.Instance.Bg);
        Assert.Equal("var(--mud-palette-primary)", avatar.Instance.Fg);
        Assert.Contains(
            "background:color-mix(in srgb, var(--mud-palette-primary) 14%, transparent);",
            avatar.Find(".odc-avatar").GetAttribute("style"), StringComparison.Ordinal);
    }

    /// <summary>
    /// Removal deletes the stored bytes, so it is confirmed first (a danger action), then announced through the
    /// page's live announcer, and the cleared token is raised to the page.
    /// </summary>
    [Fact]
    public async Task Removing_a_picture_is_confirmed_announced_and_raised_to_the_page()
    {
        ctx.Render<MudDialogProvider>();
        var raised = new List<ProfileDto>();
        var section = Section(canRead: true, Guid.NewGuid(), raised);

        await section.InvokeAsync(() => section.FindComponent<OdsProfilePictureField>().Instance.OnRemove.InvokeAsync());
        profile.Verify(p => p.DeleteImageAsync(It.IsAny<CancellationToken>()), Times.Never);
        var confirm = section.FindComponents<OdsFormDialog>().Single(d => d.Instance.Open);
        Assert.Equal(OdsButtonVariant.Danger, confirm.Instance.SubmitVariant);

        await section.InvokeAsync(() => confirm.Instance.OnSubmit!());

        profile.Verify(p => p.DeleteImageAsync(It.IsAny<CancellationToken>()), Times.Once);
        var changed = Assert.Single(raised);
        Assert.Null(changed.ProfileImageVersion);
        section.Render();
        section.WaitForAssertion(() => Assert.Equal("Profile picture removed", section.FindComponent<OdsLiveAnnouncer>().Instance.Message));
    }

    /// <summary>
    /// The page owns the token: the header mark is decorative (aria-hidden, alt="") and re-renders with a token
    /// the profile section raises, so an upload shows in the header with no reload.
    /// </summary>
    [Fact]
    public async Task The_page_header_mark_is_decorative_and_follows_the_token_the_section_raises()
    {
        // The page's own load stays off: the test sets the state that load would have produced.
        ctx.UseInteractivity(false);
        var page = ctx.Render<AccountPage>();
        ComponentState.Set(page.Instance, "_isLoading", false);
        ComponentState.Set(page.Instance, "_userId", "u-1");
        ComponentState.Set(page.Instance, "_canReadProfileImages", true);
        page.Render();
        Assert.Empty(page.FindAll(".ph-avatar img"));

        var version = Guid.NewGuid();
        var section = page.FindComponent<AccountProfileSection>();
        await page.InvokeAsync(() => section.Instance.ProfileChanged.InvokeAsync(new ProfileDto { FirstName = "Kari", ProfileImageVersion = version }));

        var avatar = page.Find(".ph-avatar");
        Assert.Equal("true", avatar.GetAttribute("aria-hidden"));
        var img = avatar.QuerySelector("img")!;
        Assert.Equal($"http://localhost/api/profile-images/u-1?v={version}", img.GetAttribute("src"));
        Assert.Equal(string.Empty, img.GetAttribute("alt"));
        Assert.Equal("lazy", img.GetAttribute("loading"));
        Assert.Equal("async", img.GetAttribute("decoding"));
    }
}
