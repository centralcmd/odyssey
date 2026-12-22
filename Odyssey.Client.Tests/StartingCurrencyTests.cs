using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Pages.Finance.Instruments;
using Odyssey.Client.Services;
using Odyssey.Client.Theme;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Every finance form that asks for a currency starts in the user's default currency, or in the account's own when it
/// belongs to one. The preference is never the first option offered, so a form that ignores it cannot pass.
/// </summary>
public sealed class StartingCurrencyTests : IAsyncLifetime
{
    static StartingCurrencyTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly Guid SavingsId = Guid.NewGuid();
    private static readonly string[] Active = ["EUR", "NOK", "SEK"];

    private readonly BunitContext ctx = PageTestContext.Create();
    private readonly Mock<IUserPreferenceService> preferences = new();
    private readonly Mock<IReferenceDataCache> reference = new() { DefaultValueProvider = new PageTestContext.EmptySuccess() };

    public StartingCurrencyTests()
    {
        var currencies = Active.Select(code => Currency(code)).Append(Currency("CHF", archived: true)).ToList();
        reference.Setup(r => r.CurrenciesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(currencies);
        reference.Setup(r => r.ActiveCurrenciesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([.. currencies.Where(c => c.Archived is null)]);
        reference.Setup(r => r.CurrencyOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([.. Active.Select(c => new OdsOption(c, c))]);
        ctx.Services.AddSingleton(reference.Object);

        var accounts = new Mock<IAccountsApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        accounts.Setup(a => a.ListAllAsync(It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingAccount>>.Success(
                [new ExistingAccount { AccountId = SavingsId, Name = "Holiday Savings", Description = "", Opened = DateTime.UtcNow, CurrencyCode = "EUR" }],
                HttpStatusCode.OK));
        ctx.Services.AddSingleton(accounts.Object);

        preferences.SetupGet(p => p.DefaultCurrency).Returns("SEK");
        ctx.Services.AddSingleton(preferences.Object);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ctx.DisposeAsync();

    [Fact]
    public void A_new_account_starts_in_the_default_currency() =>
        AssertPicker(Render<CreateAccountDialog>(), "SEK");

    [Fact]
    public void A_new_budget_starts_in_the_default_currency() =>
        AssertPicker(Render<CreateBudgetDialog>(), "SEK");

    [Fact]
    public void A_new_property_starts_in_the_default_currency() =>
        AssertPicker(Render<PropertyDialog>(), "SEK");

    [Fact]
    public void A_new_tax_statement_starts_in_the_default_currency() =>
        AssertPicker(Render<CreateTaxStatementDialog>(), "SEK");

    [Fact]
    public void A_new_instrument_starts_in_the_default_currency() =>
        AssertPicker(Render<InstrumentDialog>(), "SEK");

    [Fact]
    public void A_new_exchange_rate_starts_from_the_default_currency_and_leaves_the_other_side_open()
    {
        var cut = Render<CreateExchangeRateDialog>();

        cut.WaitForAssertion(() => Assert.Equal("SEK", Picker(cut, "From currency").Instance.Value));
        Assert.Null(Picker(cut, "To currency").Instance.Value);
    }

    [Fact]
    public async Task The_same_currency_on_both_sides_is_refused_on_the_to_field()
    {
        var cut = Render<CreateExchangeRateDialog>();
        cut.WaitForAssertion(() => Assert.Equal("SEK", Picker(cut, "From currency").Instance.Value));

        await cut.InvokeAsync(() => Picker(cut, "To currency").Instance.ValueChanged.InvokeAsync("SEK"));
        Assert.Null(Picker(cut, "To currency").Instance.Error);

        cut.FindAll("button").Single(b => b.TextContent.Contains("Create rate", StringComparison.Ordinal)).Click();
        cut.WaitForAssertion(() => Assert.Equal("From and To currencies must differ.", Picker(cut, "To currency").Instance.Error));

        await cut.InvokeAsync(() => Picker(cut, "To currency").Instance.ValueChanged.InvokeAsync("NOK"));
        cut.WaitForAssertion(() => Assert.Null(Picker(cut, "To currency").Instance.Error));
    }

    [Fact]
    public void A_new_contract_term_starts_in_the_default_currency() =>
        AssertAmount(Render<AddTermDialog>((nameof(AddTermDialog.Contract), Contract())), "SEK");

    [Fact]
    public void An_archived_default_currency_leaves_a_new_instrument_on_the_first_active_one()
    {
        preferences.SetupGet(p => p.DefaultCurrency).Returns("CHF");

        AssertPicker(Render<InstrumentDialog>(), "EUR");
    }

    [Fact]
    public void An_archived_default_currency_leaves_a_new_property_on_the_first_active_one()
    {
        preferences.SetupGet(p => p.DefaultCurrency).Returns("CHF");

        AssertPicker(Render<PropertyDialog>(), "EUR");
    }

    [Fact]
    public void An_archived_default_currency_leaves_a_new_exchange_rate_unset()
    {
        preferences.SetupGet(p => p.DefaultCurrency).Returns("CHF");
        var cut = Render<CreateExchangeRateDialog>();

        cut.WaitForAssertion(() => Assert.NotEmpty(Picker(cut, "From currency").Instance.Options));
        Assert.Null(Picker(cut, "From currency").Instance.Value);
    }

    [Fact]
    public void A_contract_terms_archived_default_currency_is_not_offered_so_the_question_is_asked()
    {
        preferences.SetupGet(p => p.DefaultCurrency).Returns("CHF");

        AssertAmount(Render<AddTermDialog>((nameof(AddTermDialog.Contract), Contract())), "");
    }

    [Fact]
    public async Task A_new_price_in_an_existing_series_starts_in_that_series_currency()
    {
        var cut = RenderTermIn("EUR");
        AssertAmount(cut, "SEK");

        // The same series the server would file it under: case and spacing do not matter.
        await NameAsync(cut, " monthly  RENT ");
        AssertAmount(cut, "EUR");

        await NameAsync(cut, "Parking");
        AssertAmount(cut, "SEK");
    }

    [Fact]
    public async Task A_series_in_an_archived_currency_keeps_it()
    {
        var cut = RenderTermIn("CHF");
        AssertAmount(cut, "SEK");

        await NameAsync(cut, "Monthly rent");

        AssertAmount(cut, "CHF");
        Assert.Contains(cut.FindComponent<OdsMoneyField>().Instance.CurrencyOptions!, o => o.Value == "CHF");
    }

    [Fact]
    public async Task A_currency_the_reader_chose_survives_a_name_change()
    {
        var cut = RenderTermIn("EUR");
        AssertAmount(cut, "SEK");

        await cut.InvokeAsync(() => cut.FindComponent<OdsMoneyField>().Instance.CurrencyChanged.InvokeAsync("NOK"));
        await NameAsync(cut, "Monthly rent");

        AssertAmount(cut, "NOK");
    }

    [Theory]
    [InlineData("NOK")]
    [InlineData("CHF")]
    public void Editing_a_contract_term_keeps_its_own_currency_even_an_archived_one(string code)
    {
        AssertAmount(
            Render<AddTermDialog>(
                (nameof(AddTermDialog.Contract), Contract()),
                (nameof(AddTermDialog.Term), Price(code, DateTime.UtcNow)),
                (nameof(AddTermDialog.Existing), (IReadOnlyList<ExistingTerm>)[Price("EUR", DateTime.UtcNow.AddYears(-1))])),
            code);
    }

    [Fact]
    public async Task A_term_without_a_currency_reopened_as_an_amount_starts_in_the_default()
    {
        var rate = new ExistingTerm
        {
            TermId = Guid.NewGuid(),
            Label = "Interest",
            Value = 0.05m,
            ValueUnit = TermValueUnit.Percentage,
            EffectiveFrom = DateTime.UtcNow,
        };
        var cut = Render<AddTermDialog>((nameof(AddTermDialog.Contract), Contract()), (nameof(AddTermDialog.Term), rate));

        await cut.InvokeAsync(() => cut.FindComponents<OdsSegmentedControl>().Single(c => c.Instance.AriaLabel == "Kind")
            .Instance.ValueChanged.InvokeAsync(nameof(TermValueUnit.Amount)));

        AssertAmount(cut, "SEK");
    }

    [Fact]
    public void A_contract_term_still_offers_the_default_when_the_currencies_fail_to_load()
    {
        reference.Setup(r => r.CurrenciesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);

        AssertAmount(Render<AddTermDialog>((nameof(AddTermDialog.Contract), Contract())), "SEK");
    }

    [Fact]
    public async Task Naming_a_series_that_supplies_the_currency_clears_the_missing_currency_error()
    {
        preferences.SetupGet(p => p.DefaultCurrency).Returns((string?)null);
        var cut = RenderTermIn("EUR");
        AssertAmount(cut, "");
        await cut.InvokeAsync(() => cut.FindComponent<OdsMoneyField>().Instance.ValueChanged.InvokeAsync("100"));

        cut.FindAll("button").Single(b => b.TextContent.Contains("Create term", StringComparison.Ordinal)).Click();
        cut.WaitForAssertion(() => Assert.Contains("currency", cut.FindComponent<OdsMoneyField>().Instance.Error, StringComparison.OrdinalIgnoreCase));

        await NameAsync(cut, "Monthly rent");

        AssertAmount(cut, "EUR");
        Assert.Null(cut.FindComponent<OdsMoneyField>().Instance.Error);
    }

    [Fact]
    public void Editing_a_property_keeps_its_archived_currency()
    {
        var property = new ExistingProperty
        {
            PropertyId = Guid.NewGuid(),
            Name = "Cabin",
            Description = "",
            Type = PropertyType.RealEstate,
            CurrencyCode = "CHF",
        };

        var cut = Render<PropertyDialog>((nameof(PropertyDialog.Property), property));

        cut.WaitForAssertion(() => Assert.NotEmpty(Assert.Single(cut.FindComponents<OdsCurrencySelect>()).Instance.Options));
        AssertPicker(cut, "CHF");
    }

    [Fact]
    public void Editing_an_instrument_keeps_its_own_currency()
    {
        var instrument = new ExistingInstrument
        {
            InstrumentId = Guid.NewGuid(),
            Type = InstrumentType.Stock,
            Symbol = "EQNR",
            MicCode = "XOSL",
            Name = "Equinor",
            CurrencyCode = "NOK",
        };

        var cut = Render<InstrumentDialog>((nameof(InstrumentDialog.Instrument), instrument));

        cut.WaitForAssertion(() => Assert.NotEmpty(Assert.Single(cut.FindComponents<OdsCurrencySelect>()).Instance.Options));
        AssertPicker(cut, "NOK");
    }

    [Fact]
    public void A_new_transaction_without_an_account_starts_in_the_default_currency() =>
        AssertAmount(Render<CreateTransactionDialog>(), "SEK");

    [Fact]
    public void A_new_transaction_opened_from_an_account_starts_in_that_accounts_currency() =>
        AssertAmount(
            Render<CreateTransactionDialog>(
                (nameof(CreateTransactionDialog.DefaultAccountId), SavingsId), (nameof(CreateTransactionDialog.LockAccount), true)),
            "EUR");

    [Fact]
    public void Choosing_an_account_on_a_new_transaction_switches_to_its_currency()
    {
        var cut = Render<CreateTransactionDialog>();
        AssertAmount(cut, "SEK");

        cut.Find("button.aam-type-trigger").Click();
        cut.WaitForElement("[role='menuitemradio']").Click();

        AssertAmount(cut, "EUR");
    }

    [Theory]
    [InlineData("sek", "SEK")]
    [InlineData("CHF", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_default_is_matched_to_an_offered_option(string? preferred, string? expected) =>
        Assert.Equal(expected, StartingCurrency.From(preferred, Active.Select(c => new OdsOption(c, c))));

    /// <summary>A new term on a contract whose "Monthly rent" was once in NOK and is now in <paramref name="latest"/>.</summary>
    private IRenderedComponent<ProvidersHost> RenderTermIn(string latest) =>
        Render<AddTermDialog>(
            (nameof(AddTermDialog.Contract), Contract()),
            (nameof(AddTermDialog.Existing), (IReadOnlyList<ExistingTerm>)[Price(latest, DateTime.UtcNow.AddYears(-1)), Price("NOK", DateTime.UtcNow.AddYears(-2))]));

    private static ExistingTerm Price(string currency, DateTime from) => new()
    {
        TermId = Guid.NewGuid(),
        Label = "Monthly rent",
        Value = 100m,
        ValueUnit = TermValueUnit.Amount,
        CurrencyCode = currency,
        EffectiveFrom = from,
    };

    private static Task NameAsync(IRenderedComponent<ProvidersHost> cut, string name) =>
        cut.InvokeAsync(() => cut.FindComponents<OdsCombobox>().Single(c => c.Instance.InputId == "trm-label").Instance.ValueChanged.InvokeAsync(name));

    private static ExistingCurrency Currency(string code, bool archived = false) => new()
    {
        CurrencyCode = code,
        Name = code,
        Symbol = code,
        Archived = archived ? DateTime.UtcNow : null,
    };

    private static ExistingContract Contract() => new()
    {
        ContractId = Guid.NewGuid(),
        Name = "Lease",
        Type = ContractType.Rental,
        StartDate = DateTime.UtcNow,
        CreatedAtUtc = DateTime.UtcNow,
    };

    private IRenderedComponent<ProvidersHost> Render<TDialog>(params (string Name, object Value)[] parameters)
        where TDialog : IComponent =>
        ctx.Render<ProvidersHost>(p => p.AddChildContent(builder =>
        {
            builder.OpenComponent<TDialog>(0);
            builder.AddComponentParameter(1, "Open", true);
            foreach (var (name, value) in parameters)
            {
                builder.AddComponentParameter(2, name, value);
            }

            builder.CloseComponent();
        }));

    private static IRenderedComponent<OdsCurrencySelect> Picker(IRenderedComponent<ProvidersHost> cut, string label) =>
        cut.FindComponents<OdsCurrencySelect>().Single(c => c.Instance.Label == label);

    private static void AssertPicker(IRenderedComponent<ProvidersHost> cut, string expected) =>
        cut.WaitForAssertion(() => Assert.Equal(expected, Assert.Single(cut.FindComponents<OdsCurrencySelect>()).Instance.Value));

    // Waits for the options too: a dialog settles its starting currency only once they have loaded.
    private static void AssertAmount(IRenderedComponent<ProvidersHost> cut, string expected) =>
        cut.WaitForAssertion(() =>
        {
            var field = Assert.Single(cut.FindComponents<OdsMoneyField>()).Instance;
            Assert.NotEmpty(field.CurrencyOptions ?? []);
            Assert.Equal(expected, field.Currency);
        });
}
