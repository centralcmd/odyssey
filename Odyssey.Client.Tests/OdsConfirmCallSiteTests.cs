using System.Collections;
using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Contacts;
using Odyssey.Client.Pages.Files;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Issue #545 §3: on every surface that asks through <see cref="OdsConfirm"/> before a delete or a detach, Cancel
/// writes nothing. Each case renders the page or section with one record, opens its prompt through the real row
/// action, checks the prompt's title, presses the real Cancel button, and then holds the record's API client to no
/// <c>Delete…</c>, <c>Detach…</c> or <c>Remove…</c> call; its control presses the danger button and sees exactly one.
/// <see cref="ContractEventSurfaceTests"/> pinned this for the contract's event log alone.
/// </summary>
/// <remarks>
/// Why every site and not the component alone: <see cref="OdsConfirmTests"/> proves Cancel answers <c>false</c>, but
/// each call site decides for itself what to do with the answer, and a site that read it the wrong way round, or
/// started its write before it asked, would delete on Cancel with the component still green.
/// <para>
/// The calendar event dialog's two prompts (an event, a series) are the only <see cref="OdsConfirm"/> call sites not
/// listed here: that dialog needs its own harness, so they are in <see cref="CalendarDeleteConfirmTests"/>.
/// </para>
/// </remarks>
public sealed class OdsConfirmCallSiteTests
{
    static OdsConfirmCallSiteTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private const string Name = "Doomed";

    private static readonly string[] AllClaims =
    [
        .. typeof(PermissionClaims).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name != nameof(PermissionClaims.Type))
            .Select(f => (string)f.GetRawConstantValue()!),
    ];

    public static TheoryData<string> Sites => [.. Cases.Keys];

    [Theory]
    [MemberData(nameof(Sites))]
    public async Task Cancel_on_the_prompt_writes_nothing(string site)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var (cut, client, action, title) = Cases[site](ctx);

        OpenPrompt(cut, action, title);
        PromptButton(cut, "Cancel").Click();

        cut.WaitForAssertion(() => Assert.DoesNotContain(cut.FindComponents<OdsConfirmDialog>(), d => d.Instance.Open));
        Assert.Empty(Writes(client));
    }

    /// <summary>
    /// The control for the theory above: the same surface and client, the danger button instead of Cancel, and exactly
    /// one write. Without it an empty write list could also mean the write goes through some other client, or under a
    /// name <see cref="Writes"/> does not count.
    /// </summary>
    [Theory]
    [MemberData(nameof(Sites))]
    public async Task Confirming_the_prompt_writes_once(string site)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var (cut, client, action, title) = Cases[site](ctx);

        OpenPrompt(cut, action, title);
        PromptButton(cut, Prompt(cut).ConfirmLabel).Click();

        cut.WaitForAssertion(() => Assert.Single(Writes(client)));
    }

    /// <summary>The calls that delete or unlink: the clients name them <c>Delete…</c>, <c>Detach…</c> or <c>Remove…</c>.</summary>
    private static IEnumerable<string> Writes(Mock client) =>
        client.Invocations
            .Select(i => i.Method.Name)
            .Where(n => n.StartsWith("Delete", StringComparison.Ordinal)
                        || n.StartsWith("Detach", StringComparison.Ordinal)
                        || n.StartsWith("Remove", StringComparison.Ordinal));

    /// <summary>A button of the open prompt, by its text, in the modal that carries the confirmation's described body.</summary>
    private static AngleSharp.Dom.IElement PromptButton(IRenderedComponent<DialogProvidersHost> cut, string label) =>
        cut.FindAll(".ods-modal").Single(m => m.QuerySelector(".odc-confirm-body") is not null)
            .QuerySelectorAll("button").Single(b => b.TextContent.Trim().EndsWith(label, StringComparison.Ordinal));

    private delegate (IRenderedComponent<DialogProvidersHost> Cut, Mock Client, string Action, string Title) Site(BunitContext ctx);

    private static readonly Dictionary<string, Site> Cases = new()
    {
        // ── Pages ──────────────────────────────────────────────────────────────────────────────
        ["Accounts"] = ctx => Page<AccountsPage, IAccountsApiClient, ExistingAccount>(ctx, "Delete", "Delete account"),
        ["Budgets"] = ctx =>
        {
            // The page reads its tag list through the cache's load-with-status, which the auto-mock answers with null.
            var cache = new Mock<IReferenceDataCache> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
            cache.Setup(c => c.TransactionTagsLoadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ReferenceDataLoad<ExistingTransactionTag>([], Failed: false));
            ctx.Services.AddSingleton(cache.Object);
            return Page<BudgetsPage, IBudgetsApiClient, ExistingBudget>(ctx, "Delete", "Delete budget");
        },
        ["Contracts"] = ctx => Page<ContractsPage, IContractsApiClient, ContractListItem>(ctx, "Delete", "Delete contract"),
        ["Contacts"] = ctx => Page<ContactsPage, IContactsApiClient, ExistingContact>(ctx, "Delete", "Delete contact"),
        ["Tax statements"] = ctx => Page<TaxStatementsPage, ITaxStatementsApiClient, ExistingTaxStatement>(ctx, "Delete", "Delete tax statement"),
        ["Journal"] = ctx => Page<JournalPage, IJournalApiClient, JournalEntrySummary>(ctx, "Delete", "Delete entry"),
        ["Tasks"] = ctx => Page<TasksPage, ITaskApiClient, JournalTaskSummary>(ctx, "Delete", "Delete task"),
        ["Files"] = ctx => Page<FilesPage, IFilesApiClient, FileListItem>(ctx, "Delete", "Delete file"),

        // ── File and document sections ─────────────────────────────────────────────────────────
        ["Account files"] = ctx =>
        {
            var client = Seeded<IAccountsApiClient, ExistingAccountFile>(ctx, Fake.Make<ExistingAccountFile>());
            return (Render<AccountFilesSection>(ctx, p => p
                .Add(s => s.AccountId, Guid.NewGuid())
                .Add(s => s.Chrome, false)
                .Add(s => s.CanDelete, true)), client, "Delete", "Detach file");
        },
        ["Transaction files"] = ctx =>
        {
            var client = Seeded<ITransactionsApiClient, ExistingTransactionFile>(ctx, Fake.Make<ExistingTransactionFile>());
            return (Render<TransactionFilesSection>(ctx, p => p
                .Add(s => s.TransactionId, Guid.NewGuid())
                .Add(s => s.Chrome, false)
                .Add(s => s.CanDelete, true)), client, "Delete", "Detach file");
        },
        ["Contract documents"] = ctx =>
        {
            var client = Seeded<IContractsApiClient, ExistingContractFile>(ctx, Fake.Make<ExistingContractFile>());
            var file = ContractFileItem.From(Fake.Make<ExistingContractFile>());
            return (Render<ContractFilesTable>(ctx, p => p
                .Add(s => s.ContractId, Guid.NewGuid())
                .Add(s => s.Files, [file])
                .Add(s => s.CanDelete, true)), client, "Delete", "Detach document");
        },
        ["Property documents"] = ctx =>
        {
            var client = Seeded<IPropertiesApiClient, ExistingPropertyFile>(ctx, Fake.Make<ExistingPropertyFile>());
            return (Render<PropertyDocumentsSection>(ctx, p => p
                .Add(s => s.Property, Fake.Make<ExistingProperty>())
                .Add(s => s.CanUpdate, true)), client, "Detach", "Detach document");
        },
        ["Tax statement documents"] = ctx =>
        {
            var client = Seeded<ITaxStatementsApiClient, ExistingTaxStatementFile>(ctx, Fake.Make<ExistingTaxStatementFile>());
            return (Render<TaxStatementFilesSection>(ctx, p => p
                .Add(s => s.StatementId, Guid.NewGuid())
                .Add(s => s.Files, [Fake.Make<ExistingTaxStatementFile>()])
                .Add(s => s.Chrome, false)
                .Add(s => s.CanDelete, true)), client, "Delete", "Detach document");
        },

        // ── Estimates, terms, events, budget items ─────────────────────────────────────────────
        ["Account estimates"] = ctx =>
        {
            var client = Seeded<IAccountsApiClient, ExistingAccountEstimate>(ctx, Fake.Make<ExistingAccountEstimate>());
            return (Render<AccountEstimatesSection>(ctx, p => p
                .Add(s => s.Account, Fake.Make<ExistingAccount>())
                .Add(s => s.Chrome, false)
                .Add(s => s.CanWrite, true)), client, "Delete", "Delete estimate?");
        },
        ["Property estimates"] = ctx =>
        {
            var client = Seeded<IPropertiesApiClient, ExistingPropertyEstimate>(ctx, Fake.Make<ExistingPropertyEstimate>());
            return (Render<PropertyEstimatesSection>(ctx, p => p
                .Add(s => s.Property, Fake.Make<ExistingProperty>())
                .Add(s => s.CanWrite, true)), client, "Delete", "Delete estimate?");
        },
        ["Contract terms"] = ctx =>
        {
            var client = Seeded<IContractsApiClient, ExistingTerm>(ctx, Fake.Make<ExistingTerm>());
            return (Render<ContractTermsSection>(ctx, p => p
                .Add(s => s.Contract, Fake.Make<ExistingContract>())
                .Add(s => s.CanWrite, true)), client, "Delete", "Delete term?");
        },
        ["Contract events"] = ctx =>
        {
            var client = Seeded<IContractsApiClient, ExistingContractEvent>(ctx, Fake.Make<ExistingContractEvent>());
            return (Render<ContractEventsSection>(ctx, p => p
                .Add(s => s.Contract, Fake.Make<ExistingContract>())
                .Add(s => s.CanUpdate, true)), client, "Delete", "Delete event?");
        },
        ["Contract parties"] = ctx =>
        {
            var client = Seeded<IContractsApiClient, ExistingContractParty>(ctx, Fake.Make<ExistingContractParty>());
            var party = Fake.Make<ExistingContractParty>();
            party.Kind = ContractPartyKind.Account;
            party.Account = Fake.Make<ContractAccountReference>();
            var contract = Fake.Make<ExistingContract>();
            contract.Parties = [party];
            return (Render<ContractDetailView>(ctx, p => p
                .Add(s => s.Contract, contract)
                .Add(s => s.CanWrite, true)), client, "Detach party", "Detach party");
        },
        ["Property events"] = ctx =>
        {
            var client = Seeded<IPropertiesApiClient, ExistingPropertyEvent>(ctx, Fake.Make<ExistingPropertyEvent>());
            return (Render<PropertyEventsSection>(ctx, p => p
                .Add(s => s.Property, Fake.Make<ExistingProperty>())
                .Add(s => s.CanUpdate, true)), client, "Delete", "Delete event?");
        },
        ["Budget items"] = ctx =>
        {
            var client = Seeded<IBudgetItemsApiClient, ExistingBudgetItem>(ctx, Fake.Make<ExistingBudgetItem>());
            return (Render<BudgetItemsSection>(ctx, p => p
                .Add(s => s.BudgetId, Guid.NewGuid())
                .Add(s => s.Items, [Fake.Make<ExistingBudgetItem>()])
                .Add(s => s.Chrome, false)
                .Add(s => s.CanDelete, true)), client, "Delete", "Delete budget item");
        },
    };

    private static (IRenderedComponent<DialogProvidersHost>, Mock, string, string) Page<TPage, TClient, TRecord>(
        BunitContext ctx, string action, string title)
        where TPage : IComponent
        where TClient : class
        where TRecord : class
    {
        var client = Seeded<TClient, TRecord>(ctx, Fake.Make<TRecord>());
        return (Render<TPage>(ctx, _ => { }), client, action, title);
    }

    /// <summary>A mock of <typeparamref name="TClient"/> whose every list of <typeparamref name="TRecord"/> holds <paramref name="record"/>.</summary>
    private static Mock<TClient> Seeded<TClient, TRecord>(BunitContext ctx, TRecord record)
        where TClient : class
    {
        var mock = new Mock<TClient> { DefaultValueProvider = new OneRecord(typeof(TRecord), record!) };
        ctx.Services.AddSingleton(mock.Object);
        return mock;
    }

    private static IRenderedComponent<DialogProvidersHost> Render<TComponent>(
        BunitContext ctx, Action<ComponentParameterCollectionBuilder<TComponent>> parameters)
        where TComponent : IComponent =>
        ctx.Render<DialogProvidersHost>(p => p.AddChildContent(parameters));

    /// <summary>
    /// Opens the prompt the way a user does: the record's row menu, then its <paramref name="action"/> item; or, where
    /// the surface offers the action as its own button, that button.
    /// </summary>
    private static void OpenPrompt(IRenderedComponent<DialogProvidersHost> cut, string action, string title)
    {
        cut.WaitForAssertion(() => Assert.True(
            Menus(cut, action).Any() || ActionButtons(cut, action).Any() || cut.FindComponents<MudMenu>().Any(),
            $"Nothing offers '{action}' for the record:\n{cut.Markup}"));

        // Click, never ClickAsync: the handler awaits the prompt's answer, so awaiting the click would wait forever.
        if (ActionButtons(cut, action).FirstOrDefault() is { } button)
        {
            button.Click();
        }
        else
        {
            // The design system's row menu where the surface has one, else the MudMenu a card still hand-builds.
            var trigger = Menus(cut, action).FirstOrDefault()?.Find("button")
                          ?? cut.FindComponents<MudMenu>().First().Find("button");
            trigger.Click();
            cut.WaitForAssertion(() => Assert.NotEmpty(MenuItems(cut, action)));
            MenuItems(cut, action).First().Click();
        }

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<OdsConfirmDialog>(), d => d.Instance.Open));
        // The surface's own prompt, so a case cannot pass on some other record's.
        Assert.Equal(title, Prompt(cut).Title);
    }

    /// <summary>The open prompt: a surface can hold more than one (a contract's detail view and its event log).</summary>
    private static OdsConfirmDialog Prompt(IRenderedComponent<DialogProvidersHost> cut) =>
        cut.FindComponents<OdsConfirmDialog>().Single(d => d.Instance.Open).Instance;

    private static IEnumerable<IRenderedComponent<OdsMenu>> Menus(IRenderedComponent<DialogProvidersHost> cut, string action) =>
        cut.FindComponents<OdsMenu>().Where(m => m.Instance.Items.Any(i => i.Label == action));

    private static IEnumerable<AngleSharp.Dom.IElement> ActionButtons(IRenderedComponent<DialogProvidersHost> cut, string action) =>
        cut.FindAll("button[aria-label]").Where(b => b.GetAttribute("aria-label")!.StartsWith($"{action} ", StringComparison.Ordinal));

    private static IEnumerable<AngleSharp.Dom.IElement> MenuItems(IRenderedComponent<DialogProvidersHost> cut, string action) =>
        cut.FindAll(".mud-menu-item").Where(i => i.TextContent.Trim().EndsWith(action, StringComparison.Ordinal));

    /// <summary>An empty success for everything, except that a list (or a page) of the seeded type holds the one record.</summary>
    private sealed class OneRecord(Type recordType, object record) : PageTestContext.EmptySuccess
    {
        protected override object GetDefaultValue(Type type, Mock mock)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>)
                && type.GetGenericArguments()[0] is { IsGenericType: true } result
                && result.GetGenericTypeDefinition() == typeof(Odyssey.ApiClient.ApiResult<>)
                && Seed(result.GetGenericArguments()[0]) is { } value)
            {
                var success = result.GetMethod(nameof(Odyssey.ApiClient.ApiResult<int>.Success))!
                    .Invoke(null, [value, System.Net.HttpStatusCode.OK, null]);
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result).Invoke(null, [success])!;
            }

            return base.GetDefaultValue(type, mock);
        }

        private object? Seed(Type type)
        {
            if (type == typeof(List<>).MakeGenericType(recordType))
            {
                var list = (IList)Activator.CreateInstance(type)!;
                list.Add(record);
                return list;
            }

            if (type == typeof(PagedResult<>).MakeGenericType(recordType))
            {
                var items = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(recordType))!;
                items.Add(record);
                var page = Activator.CreateInstance(type)!;
                type.GetProperty(nameof(PagedResult<int>.Items))!.SetValue(page, items);
                type.GetProperty(nameof(PagedResult<int>.TotalCount))!.SetValue(page, 1);
                type.GetProperty(nameof(PagedResult<int>.Limit))!.SetValue(page, 50);
                return page;
            }

            return null;
        }
    }

    /// <summary>
    /// A plausible record of any DTO: every settable value filled, nested records built in turn, collections empty and
    /// optional values left out, except the names (which read <see cref="Name"/>) and a content type.
    /// </summary>
    private static class Fake
    {
        private static readonly NullabilityInfoContext Nullability = new();
        private static readonly string[] AlwaysFilled = ["Name", "Title", "FileName", "DisplayName", "ResolvedDisplayName", "FirstName", "LastName", "ContentType"];

        public static T Make<T>() where T : class => (T)Make(typeof(T), 0)!;

        private static object? Make(Type type, int depth)
        {
            if (depth > 3)
            {
                return null;
            }

            // A positional record has no parameterless constructor: fill its parameters the same way.
            var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
            if (ctor is null)
            {
                return null;
            }

            var instance = ctor.Invoke([.. ctor.GetParameters().Select(p => Value(p.ParameterType, p.Name!, Nullability.Create(p).WriteState, depth))]);
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                         .Where(p => p.SetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0))
            {
                if (Value(p.PropertyType, p.Name, Nullability.Create(p).WriteState, depth) is { } value)
                {
                    p.SetValue(instance, value);
                }
            }

            return instance;
        }

        private static object? Value(Type type, string name, NullabilityState state, int depth)
        {
            var optional = state == NullabilityState.Nullable;
            if (Nullable.GetUnderlyingType(type) is not null)
            {
                return null;
            }

            if (type == typeof(string))
            {
                return optional && !AlwaysFilled.Contains(name) ? null : Text(name);
            }

            if (type.IsEnum)
            {
                return Enum.GetValues(type).GetValue(0);
            }

            if (type == typeof(Guid))
            {
                return Guid.NewGuid();
            }

            if (type == typeof(DateTime))
            {
                return new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            }

            if (type == typeof(DateOnly))
            {
                return new DateOnly(2026, 6, 1);
            }

            if (type == typeof(DateTimeOffset))
            {
                return new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
            }

            if (type == typeof(decimal))
            {
                return 100m;
            }

            if (type == typeof(int) || type == typeof(long) || type == typeof(double))
            {
                return Convert.ChangeType(1, type, System.Globalization.CultureInfo.InvariantCulture);
            }

            if (type.IsValueType)
            {
                return null;
            }

            if (type.IsArray)
            {
                return Array.CreateInstance(type.GetElementType()!, 0);
            }

            if (type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
            {
                var args = type.GetGenericArguments();
                var concrete = args.Length == 2
                    ? typeof(Dictionary<,>).MakeGenericType(args)
                    : type.IsInterface ? typeof(List<>).MakeGenericType(args) : type;
                return Activator.CreateInstance(concrete);
            }

            return optional ? null : Make(type, depth + 1);
        }

        private static string Text(string property) => property switch
        {
            _ when property.Contains("Currency", StringComparison.Ordinal) => "NOK",
            "ContentType" => "application/pdf",
            "FileName" => $"{Name}.pdf",
            _ when property.Contains("Email", StringComparison.Ordinal) => "doomed@example.org",
            _ when property.Contains("Url", StringComparison.Ordinal) || property.Contains("Uri", StringComparison.Ordinal) => "https://example.org/",
            _ when property.Contains("Colo", StringComparison.Ordinal) => "#336699",
            _ when property.Contains("Icon", StringComparison.Ordinal) => "label",
            _ when property.Contains("Country", StringComparison.Ordinal) => "NO",
            _ when property.Contains("Language", StringComparison.Ordinal) || property.Contains("Culture", StringComparison.Ordinal) => "en",
            _ when property.Contains("TimeZone", StringComparison.Ordinal) => "Europe/Oslo",
            _ => Name,
        };
    }
}
