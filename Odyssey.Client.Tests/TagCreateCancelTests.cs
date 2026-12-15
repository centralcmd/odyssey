using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Pages.Internet;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Pages.Library;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Books;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Internet;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Recipes;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Issue #613: a tag field's inline create POSTs as soon as its row is clicked, so cancelling the dialog still
/// leaves the tag on the server. Every host reports the tags it minted when it closes, so its page can re-read
/// its list; the page side is covered by <c>TagCreateCancelPageTests</c>.
/// </summary>
public sealed class TagCreateCancelTests
{
    static TagCreateCancelTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    public static TheoryData<Type, Type> Hosts => new()
    {
        { typeof(CreateTransactionDialog), typeof(ExistingTransactionTag) },
        { typeof(CreateTaxStatementDialog), typeof(ExistingTransactionTag) },
        { typeof(CreateBudgetItemDialog), typeof(ExistingTransactionTag) },
        { typeof(NewsFeedDialog), typeof(ExistingNewsTag) },
        { typeof(CreateJournalEntryDialog), typeof(ExistingJournalTag) },
        { typeof(CreateTaskDialog), typeof(ExistingJournalTaskTag) },
        { typeof(RecipeDialog), typeof(ExistingRecipeTag) },
        { typeof(BookDialog), typeof(ExistingBookTag) },
    };

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task Cancel_reports_the_tags_created_inline(Type dialog, Type tagType)
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.RecipeTagsRead, PermissionClaims.BookTagsRead);
        var created = Guid.NewGuid();
        RegisterCreator(ctx, tagType, [created]);
        var reports = new List<IReadOnlyCollection<Guid>>();

        var cut = ctx.Render<Host>(p => p
            .Add(h => h.Dialog, dialog)
            .Add(h => h.OnTagsCreated, ids => reports.Add(ids)));
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Cancel"));
        await cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == "Cancel").Click());

        cut.WaitForAssertion(() => Assert.Equal([created], Assert.Single(reports)));
    }

    /// <summary>
    /// Esc, the scrim and the close button: MudBlazor hides the dialog itself, and OdsModal raises both
    /// <c>OpenChanged</c> and <c>OnClose</c>. The tags are reported once.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task Escape_reports_the_tags_created_inline_once(Type dialog, Type tagType)
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.RecipeTagsRead, PermissionClaims.BookTagsRead);
        var created = Guid.NewGuid();
        RegisterCreator(ctx, tagType, [created]);
        var reports = new List<IReadOnlyCollection<Guid>>();

        var cut = ctx.Render<Host>(p => p
            .Add(h => h.Dialog, dialog)
            .Add(h => h.OnTagsCreated, ids => reports.Add(ids)));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindComponents<MudDialog>()));
        // The inline MudDialog OdsModal declares (the provider renders its own copy, with no VisibleChanged); the
        // host's own modal comes first, ahead of any discard or reload confirm.
        var modal = cut.FindComponents<MudDialog>().First(d => d.Instance.VisibleChanged.HasDelegate);
        await cut.InvokeAsync(() => modal.Instance.VisibleChanged.InvokeAsync(false));

        cut.WaitForAssertion(() => Assert.Equal([created], Assert.Single(reports)));
    }

    /// <summary>Every component that can mint a tag inline lets its page hear of it (the News page is its own host).</summary>
    [Fact]
    public void Every_tag_create_host_declares_on_tags_created()
    {
        var hosts = typeof(TagQuickCreate<>).Assembly.GetTypes()
            .Where(t => typeof(IComponent).IsAssignableFrom(t) && !t.IsAbstract)
            .Where(t => t.GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                .Any(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(ITagQuickCreate<>)))
            .Where(t => t != typeof(NewsPage))
            .ToList();

        Assert.NotEmpty(hosts);
        Assert.All(hosts, h => Assert.Equal(typeof(EventCallback<IReadOnlyCollection<Guid>>), h.GetProperty("OnTagsCreated")?.PropertyType));
        Assert.Equal(Hosts.Count, hosts.Count);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public async Task Cancel_without_a_create_reports_nothing(Type dialog, Type tagType)
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.RecipeTagsRead, PermissionClaims.BookTagsRead);
        RegisterCreator(ctx, tagType, []);
        var reports = new List<IReadOnlyCollection<Guid>>();
        var closed = false;

        var cut = ctx.Render<Host>(p => p
            .Add(h => h.Dialog, dialog)
            .Add(h => h.OnTagsCreated, ids => reports.Add(ids))
            .Add(h => h.OnClosed, () => closed = true));
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Cancel"));
        await cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == "Cancel").Click());

        cut.WaitForAssertion(() => Assert.True(closed));
        Assert.Empty(reports);
    }

    private static void RegisterCreator(BunitContext ctx, Type tagType, IReadOnlyList<Guid> created) =>
        typeof(TagCreateCancelTests).GetMethod(nameof(Creator), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(tagType).Invoke(null, [ctx, created]);

    // Taken once, as the real creator does: a second close signal reports nothing more.
    private static void Creator<TTag>(BunitContext ctx, IReadOnlyList<Guid> created)
    {
        var pending = created;
        var creator = new Mock<ITagQuickCreate<TTag>>();
        creator.Setup(c => c.WhenSettledAsync()).Returns(Task.CompletedTask);
        creator.Setup(c => c.Resolve(It.IsAny<string?>())).Returns((string? id) => id);
        creator.Setup(c => c.TakeCreatedIds()).Returns(() =>
        {
            var taken = pending;
            pending = [];
            return taken;
        });
        ctx.Services.AddSingleton(creator.Object);
    }

    /// <summary>The dialog, open, beside MudBlazor's providers.</summary>
    public sealed class Host : ComponentBase
    {
        [Parameter] public Type Dialog { get; set; } = default!;
        [Parameter] public Action<IReadOnlyCollection<Guid>> OnTagsCreated { get; set; } = _ => { };
        [Parameter] public Action OnClosed { get; set; } = () => { };

        private bool _open = true;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent(2, Dialog);
            builder.AddComponentParameter(3, "Open", _open);
            builder.AddComponentParameter(4, "OpenChanged", EventCallback.Factory.Create<bool>(this, open =>
            {
                _open = open;
                if (!open)
                {
                    OnClosed();
                }
            }));
            builder.AddComponentParameter(5, "OnTagsCreated", EventCallback.Factory.Create<IReadOnlyCollection<Guid>>(this, OnTagsCreated));
            builder.CloseComponent();
        }
    }
}
