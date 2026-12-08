using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Authorization;

namespace Odyssey.Client.Pages.Finance;

public partial class Home
{
    // ── Data ──
    private List<ExistingAccount> _accounts = [];
    private List<ExistingTransaction> _transactions = [];
    private List<OdsLinePoint> _chartSeries = [];

    // The reconstructed series (GET /api/accounts/net-worth-history). Null means the call did not
    // land, which is a different state from a 200 carrying an EmptyReason — one says the request
    // failed, the other says the data is known and known to be empty.
    private NetWorthHistory? _history;

    // Server-computed totals (GET /api/accounts/totals). Null means the call did not
    // succeed — the header and chart then withhold the figure rather than substituting
    // a naive sum, which is the defect this replaced.
    private AccountTotals? _totals;
    // The main currency's own decimals. Null means the reference-data lookup failed, which is what
    // _currencyFormatIsDegraded reports; the figures still render, in the default two decimals.
    private int? _mainCurrencyMinorUnits;

    // Every currency's decimals, for the recent-transaction rows: each is in its OWN account's
    // currency, not the main one, so one lookup is not enough. Empty on a failed load, which costs
    // the precision of a zero-decimal currency and nothing about the denomination.
    private Dictionary<string, int> _minorUnitsByCode = new(StringComparer.OrdinalIgnoreCase);

    // ── State ──
    private bool _isLoadingAccounts = true;
    private bool _isLoadingHistory = true;
    private bool _isLoadingTransactions = true;

    // ── Permissions ──
    private bool _canReadAccounts;
    private bool _canReadWeather;
    private bool _canReadNews;
    private bool _canUpdateNews;
    private bool _canReadTransactions;
    private bool _canReadInstrumentPrices;
    private bool _canReadExchangeRates;
    private bool _canReadBudgets;

    // The currencies the reader's live accounts hold — the exchange-rate chart offers them first. A new list only
    // when the accounts load, so the card reorders once rather than on every render.
    private IReadOnlyCollection<string> _heldCurrencyCodes = [];

    // The display currency, once resolved (issue #452 §3.5): null until then, so the Watchlist card makes no
    // request with a currency the reader has not got.
    private string? _resolvedMainCurrency;

    private string _firstName = string.Empty;

    // ── Net-worth chart period ──
    private const string PageStateKey = "home-page";
    private NetWorthRange _range = NetWorthRange.Default;
    private bool _rangeDialogOpen;

    // ── Net-worth chart currency ──
    // The reader's pick from the chart's settings, kept in the same page state. Null follows the main
    // currency; a kept code that is no longer an active currency falls back to it. Only the chart follows
    // it: the header figure stays in the main currency, and each allocation well has a pick of its own.
    private string? _chartCurrencyCode;
    private IReadOnlyList<OdsOption> _currencyOptions = [];

    // The currency the drawn series was requested in, set with it, so a figure is never formatted in a
    // currency other than the one its numbers are in.
    private string? _historyCurrencyCode;

    private string ChartCurrency => _chartCurrencyCode ?? _mainCurrencyCode;

    private string HistoryCurrency => _historyCurrencyCode ?? ChartCurrency;

    // ── Allocation currencies ──
    // One pick per well — the asset well and the liability well each have their own settings button, dialog and
    // currency, kept in the same page state, so one can read NOK and the other SEK. Null follows the main
    // currency, whose figures are the header's own totals; any other code fetches the totals again in it. Only
    // that well follows it.
    private readonly AllocationPick _assetAllocation = new("asset");
    private readonly AllocationPick _liabilityAllocation = new("liability");

    // What each well draws: the header's totals for the main currency, else its own. A failed fetch falls back to
    // the header's totals, and the formatting follows whichever response is drawn, never the pick.
    private AccountTotals? ShownAssetAllocation => DashboardFigures.ShownAllocation(_assetAllocation.Totals, _totals);

    private AccountTotals? ShownLiabilityAllocation => DashboardFigures.ShownAllocation(_liabilityAllocation.Totals, _totals);

    private string ShownAssetAllocationCurrency => DashboardFigures.AllocationCurrency(ShownAssetAllocation, _mainCurrencyCode);

    private string ShownLiabilityAllocationCurrency => DashboardFigures.AllocationCurrency(ShownLiabilityAllocation, _mainCurrencyCode);

    /// <summary>Unique per page instance: the id the chart's info button is described by.</summary>
    private string ChartAboutId { get; } = $"nw-about-{Guid.NewGuid():N}";

    protected override async Task OnInitializedAsync()
    {
        if (!OperatingSystem.IsBrowser())
        {
            return;
        }

        await LoadPermissionsAsync();

        string? keptChartCurrency = null;
        string? keptAssetCurrency = null;
        string? keptLiabilityCurrency = null;
        if (_canReadAccounts && await PageState.LoadAsync<HomePageState>(PageStateKey) is { } kept)
        {
            if (kept.NetWorthRange is { Error: null } range)
            {
                _range = range.Normalized;
            }

            keptChartCurrency = kept.NetWorthCurrencyCode;
            (keptAssetCurrency, keptLiabilityCurrency) = DashboardFigures.KeptAllocationCurrencies(kept);
        }

        // The currency is resolved once, before the fan-out, for every surface that prices in it: the net-worth
        // figures, the exchange-rate chart and the Watchlist. A failed lookup costs the minor units, never the code.
        if (_canReadAccounts || _canReadInstrumentPrices || _canReadExchangeRates)
        {
            _mainCurrencyMinorUnits = await ResolveMainCurrencyMinorUnitsAsync();
            _resolvedMainCurrency = _mainCurrencyCode;
        }

        if (_canReadAccounts)
        {
            await ResolveKeptCurrenciesAsync(keptChartCurrency, keptAssetCurrency, keptLiabilityCurrency);
        }

        var work = new List<Task>();
        if (_canReadAccounts)
        {
            work.Add(LoadAccountsAsync());
        }
        else
        {
            _isLoadingAccounts = false;
        }

        if (_canReadTransactions)
        {
            work.Add(LoadTransactionsAsync());
        }
        else
        {
            _isLoadingTransactions = false;
        }

        await Task.WhenAll(work);
    }

    protected override void OnAfterRender(bool firstRender)
    {
        if (firstRender)
        {
            StateHasChanged();
        }
    }

    private async Task LoadPermissionsAsync()
    {
        var user = await AuthenticationStateProvider.GetUserAsync();

        _canReadAccounts = user.HasPermission(PermissionClaims.AccountsRead);
        _canReadWeather = user.HasPermission(PermissionClaims.WeatherRead);
        _canReadNews = user.HasPermission(PermissionClaims.NewsRead);
        _canUpdateNews = user.HasPermission(PermissionClaims.NewsUpdate);
        _canReadTransactions = user.HasPermission(PermissionClaims.TransactionsRead);
        _canReadInstrumentPrices = user.HasPermission(PermissionClaims.InstrumentPricesRead);
        _canReadExchangeRates = user.HasPermission(PermissionClaims.ExchangeRatesRead);
        _canReadBudgets = user.HasPermission(PermissionClaims.BudgetsRead) && _canReadTransactions;

        var name = user.FindFirst(ClaimTypes.Name)?.Value ?? user.Identity?.Name ?? string.Empty;
        _firstName = FirstNameFrom(name);
    }

    private async Task LoadAccountsAsync()
    {
        // The currency was resolved before the fan-out (OnInitializedAsync). It used to be resolved inside
        // LoadTotalsAsync, so a totals failure left the dashboard with no denomination at all while the
        // history call succeeded. The preference and the reference data are both client-side caches, so
        // paying for them first costs a round trip only on the very first load.
        // The accounts list supplies the count and the earliest opening, the totals endpoint the
        // headline figure, and the history endpoint the series. The list and the totals go out
        // together; the history joins them unless its window starts at the earliest opening, which
        // only the list can supply. Failures degrade silently into the header's problem rollup.
        var listTask = Accounts.ListAllAsync();
        var totalsTask = LoadTotalsAndAllocationAsync();
        if (RangeNeedsEarliest)
        {
            _accounts = (await listTask).ValueOr([]);
            await Task.WhenAll(totalsTask, LoadHistoryAsync());
        }
        else
        {
            var historyTask = LoadHistoryAsync();
            await Task.WhenAll(listTask, totalsTask, historyTask);
            _accounts = (await listTask).ValueOr([]);
        }

        _heldCurrencyCodes = ActiveAccounts.Select(a => a.CurrencyCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _isLoadingAccounts = false;
    }

    // The header's totals and each well's go out together; a failed allocation fetch that settled before the
    // header's totals is said once all have.
    private async Task LoadTotalsAndAllocationAsync()
    {
        await Task.WhenAll(LoadTotalsAsync(), LoadAllocationAsync(_assetAllocation), LoadAllocationAsync(_liabilityAllocation));
        AnnounceAllocationFallback(_assetAllocation);
        AnnounceAllocationFallback(_liabilityAllocation);
    }

    // The reconstructed series over the reader's period. `to` is sent only for a custom end the
    // date field bounded at today-in-UTC: one built from DateTime.Now (local) is tomorrow-in-UTC
    // anywhere east of UTC, which the server rejects outright with a 400.
    private async Task LoadHistoryAsync()
    {
        // A range change can overtake an earlier, slower request; only the latest one may land.
        var version = ++_historyRequest;
        var (from, to, interval) = _range.ResolveRequest(TodayUtc, EarliestOpened);
        var currency = ChartCurrency;
        var result = await Accounts.GetNetWorthHistoryAsync(currency, interval, from, to);
        if (version != _historyRequest)
        {
            return;
        }

        // A failed call leaves _history null. There is no fallback series: when the data is not
        // there, the chart is not there.
        _history = result.IsSuccess ? result.Value : null;
        _historyCurrencyCode = currency;
        _chartSeries = DashboardFigures.BuildSeries(_history);
        _isLoadingHistory = false;
    }

    private int _historyRequest;

    private bool RangeNeedsEarliest => _range.NeedsEarliest;

    private static DateOnly TodayUtc => DateOnly.FromDateTime(DateTime.UtcNow);

    private DateOnly? EarliestOpened => NetWorthRange.EarliestOpening(_accounts);

    private async Task ApplyRangeAsync(NetWorthRange range)
    {
        _range = range;
        SavePageState();
        _isLoadingHistory = true;
        await LoadHistoryAsync();
    }

    // One writer for the page state, so a save from one surface never drops another's setting.
    private void SavePageState() => PageState.QueueSave(PageStateKey, new HomePageState
    {
        NetWorthRange = _range,
        NetWorthCurrencyCode = _chartCurrencyCode,
        AssetAllocationCurrencyCode = _assetAllocation.CurrencyCode,
        LiabilityAllocationCurrencyCode = _liabilityAllocation.CurrencyCode,
    });

    private Task ApplyAssetAllocationCurrencyAsync(string code) => ApplyAllocationCurrencyAsync(_assetAllocation, code);

    private Task ApplyLiabilityAllocationCurrencyAsync(string code) => ApplyAllocationCurrencyAsync(_liabilityAllocation, code);

    // A well's pick changes that well alone; the other keeps its currency and its totals.
    private async Task ApplyAllocationCurrencyAsync(AllocationPick pick, string code)
    {
        pick.CurrencyCode = DashboardFigures.KeptCurrency(code, _currencyOptions, _mainCurrencyCode);
        SavePageState();
        await LoadAllocationAsync(pick);
    }

    // A well's totals in the reader's currency. The main currency needs no call of its own: the header's totals
    // are already in it. A newer pick overtakes a slower request; only the latest may land.
    private async Task LoadAllocationAsync(AllocationPick pick)
    {
        var version = ++pick.Request;
        if (pick.CurrencyCode is not { } code)
        {
            pick.Totals = null;
            pick.UnannouncedFailure = null;
            return;
        }

        var result = await Accounts.GetTotalsAsync(code);
        if (version != pick.Request)
        {
            return;
        }

        pick.Totals = result.IsSuccess ? result.Value : null;
        pick.UnannouncedFailure = pick.Totals is null ? code : null;
        AnnounceAllocationFallback(pick);
    }

    // The pick is a setting and stays as it is; a fetch that failed is said, so a well drawn in the main currency
    // and the pick its dialog shows never disagree unannounced. It waits for the header's totals: with none there
    // is no donut to explain. Called again once the first load's fetches have all settled.
    private void AnnounceAllocationFallback(AllocationPick pick)
    {
        if (DashboardFigures.AllocationFallbackToAnnounce(pick.UnannouncedFailure, _totals) is not { } code)
        {
            return;
        }

        pick.UnannouncedFailure = null;
        Snackbar.Add(DashboardFigures.AllocationFallbackMessage(pick.Side, code, _mainCurrencyCode), Severity.Warning);
    }

    // Raised by the dialog before ApplyRangeAsync, which saves and refetches for both.
    private void ApplyChartCurrency(string code) =>
        _chartCurrencyCode = DashboardFigures.KeptCurrency(code, _currencyOptions, _mainCurrencyCode);

    // A kept currency must still be an active currency, matched case-insensitively; anything else, or a
    // failed lookup, falls back to the main currency.
    private async Task ResolveKeptCurrenciesAsync(string? keptChart, string? keptAsset, string? keptLiability)
    {
        try
        {
            _currencyOptions = await ReferenceData.CurrencyOptionsAsync();
        }
        catch (HttpRequestException)
        {
            _currencyOptions = [];
        }

        _chartCurrencyCode = DashboardFigures.KeptCurrency(keptChart, _currencyOptions, _mainCurrencyCode);
        _assetAllocation.CurrencyCode = DashboardFigures.KeptCurrency(keptAsset, _currencyOptions, _mainCurrencyCode);
        _liabilityAllocation.CurrencyCode = DashboardFigures.KeptCurrency(keptLiability, _currencyOptions, _mainCurrencyCode);
    }

    // The donuts' slices are magnitudes already in their well's drawn totals' currency; each well's tint says which
    // side a figure is on, so no sign is needed.
    private string AssetAllocationFormat(decimal value, OdsDonutSlice? slice) => FormatIn(ShownAssetAllocationCurrency, value);

    private string LiabilityAllocationFormat(decimal value, OdsDonutSlice? slice) => FormatIn(ShownLiabilityAllocationCurrency, value);

    /// <summary>One allocation well's currency pick, its own totals and its dialog — independent of the other well's.</summary>
    private sealed class AllocationPick(string side)
    {
        /// <summary>"asset" or "liability": names the well in the fallback toast.</summary>
        public string Side { get; } = side;

        /// <summary>The picked currency; null follows the main currency.</summary>
        public string? CurrencyCode { get; set; }

        /// <summary>The totals fetched in <see cref="CurrencyCode"/>; null for the main currency or a failed fetch.</summary>
        public AccountTotals? Totals { get; set; }

        public bool DialogOpen { get; set; }

        public int Request { get; set; }

        /// <summary>The pick whose fetch failed and has not been said yet.</summary>
        public string? UnannouncedFailure { get; set; }
    }

    // Net worth is server-computed (issue #372's AccountTotalsService): it converts every
    // in-term account — and, when the response says PropertiesIncluded, every held property's
    // in-force estimate (issue #214) — into the user's main currency at the latest rate, applies
    // the in-force estimate replace policy (issue #182 §9), and splits assets from liabilities.
    // The dashboard used to sum ExistingAccount.Balance client-side instead, which added
    // unlike currencies as bare numbers and ignored estimates entirely.
    private async Task LoadTotalsAsync()
    {
        var result = await Accounts.GetTotalsAsync(_mainCurrencyCode);

        // Degrade silently, like the accounts load above: no toast, no figure. The FORMAT is not
        // touched here — it belongs to the user's preference, not to this response, and a totals
        // failure must not change how the chart's own figures are denominated.
        _totals = result.IsSuccess ? result.Value : null;
    }

    // The main currency's own decimals, resolved through the shared reference-data cache (JPY renders
    // none). The CODE is never at risk: _mainCurrencyCode is a real code either way, and money is
    // written with its ISO code trailing, so a failed lookup costs the minor-unit count and nothing
    // about the denomination. The header rollup says what was lost.
    private async Task<int?> ResolveMainCurrencyMinorUnitsAsync()
    {
        try
        {
            await UserPreferences.LoadUserPreferencesAsync();
            _mainCurrencyCode = UserPreferences.MainCurrency ?? DefaultMainCurrency;

            var currencies = await ReferenceData.CurrenciesAsync();
            _minorUnitsByCode = currencies
                .GroupBy(c => c.CurrencyCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => DashboardFigures.MinorUnits(g.First()), StringComparer.OrdinalIgnoreCase);

            var currency = currencies.FirstOrDefault(c =>
                string.Equals(c.CurrencyCode, _mainCurrencyCode, StringComparison.OrdinalIgnoreCase));

            return currency is null ? null : DashboardFigures.MinorUnits(currency);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private async Task LoadTransactionsAsync()
    {
        _transactions = (await Transactions.ListAllAsync(sortBy: "date", sortDir: "desc"))
            .ItemsOrToast(Snackbar, "transactions");
        _isLoadingTransactions = false;
    }

    // ── Header ──
    private string Greeting
    {
        get
        {
            var hour = DateTime.Now.Hour;
            var partOfDay = hour < 12 ? "morning" : hour < 18 ? "afternoon" : "evening";
            return string.IsNullOrWhiteSpace(_firstName)
                ? $"Good {partOfDay}"
                : $"Good {partOfDay}, {_firstName}";
        }
    }

    private string HeaderSubLine
    {
        get
        {
            if (!_canReadAccounts)
            {
                return "Welcome back to Odyssey.";
            }

            var count = ActiveAccounts.Count;
            var accounts = $"{count} account{(count == 1 ? "" : "s")}";

            // M counts every property HELD now, valued or not — N likewise counts what is held, not
            // what contributed. Named only when properties contribute to the figure (issue #215).
            if (DashboardFigures.PropertiesContribute(_totals))
            {
                var held = DashboardFigures.HeldPropertyCount(_totals);
                accounts += $" and {held} propert{(held == 1 ? "y" : "ies")}";
            }

            // No totals → no figure. A silently-wrong number is worse than an absent one,
            // and the problem rollup below says why it is missing.
            return NetWorth is { } netWorth
                ? $"Net worth {FormatMoney(netWorth)} across {accounts}"
                : $"{accounts} · net worth unavailable";
        }
    }

    // ── Net worth ──
    // The account list still drives the count and the chart's span; the FIGURE comes from
    // the server, which is the only place the exchange rates and the estimate replace
    // policy live.
    private List<ExistingAccount> ActiveAccounts => _accounts.Where(a => a.Archived is null).ToList();
    private decimal? NetWorth => _totals?.NetWorth;

    // ── The net-worth chart ──
    // Everything below reads the response and nothing else. There is no fallback series: when the
    // data is not there, the chart is not there (issue #90 §11).

    private bool _chartIsLoading => _isLoadingAccounts || _isLoadingHistory;

    // There is no "withhold the chart" state any more. It existed because an unresolved format meant a
    // wrong sigil, and the region then rendered NOTHING — no skeleton, no chart, no explanation — which
    // is its own defect. With the code-based fallback above, a failed reference-data lookup costs the
    // symbol and the minor-unit count, and the degradation is disclosed in the header rollup instead.
    private bool _currencyFormatIsDegraded => _mainCurrencyMinorUnits is null;

    private IReadOnlyList<NetWorthHistoryPoint> HistoryPoints => _history?.Points ?? [];

    // The chart surfaces read the HISTORY's flag, never the totals' (issue #215 §3.2): each surface
    // is described by the response it draws. Every property term below goes through a
    // DashboardFigures gate keyed on it.
    private bool HistoryIncludesProperties => _history?.PropertiesIncluded ?? false;

    // Tri-state, not a bool `included`: true only when a history ARRIVED with the flag false. With the
    // flag true, or with no history at all (a failed call), nothing claims "accounts only".
    private bool ChartIsAccountsOnly => _history is { PropertiesIncluded: false };

    private NetWorthInterval ChartInterval => _history?.Interval ?? NetWorthHistoryQuery.DefaultInterval;

    private string? FirstPointLabel => _chartSeries.Count > 0 ? _chartSeries[0].Label : null;

    private string? LastPointLabel => _chartSeries.Count > 0 ? _chartSeries[^1].Label : null;

    // The cause is carried on the response, so the copy names it. Inferring it from the payload is
    // impossible for several of the causes, which is why the field exists at all.
    private string ChartEmptyLabel =>
        DashboardFigures.ChartEmptyLabel(_history?.EmptyReason, HistoryIncludesProperties, HistoryCurrency);

    private string ChartCaption => DashboardFigures.ChartCaption(
        _chartSeries.Count, FirstPointLabel, LastPointLabel, ChartInterval, HistoryCurrency, ChartIsAccountsOnly);

    private string ChartAriaLabel => DashboardFigures.ChartAriaLabel(
        _chartSeries.Count, FirstPointLabel, LastPointLabel, ChartInterval,
        ChartIsAccountsOnly, DashboardFigures.PropertiesContribute(_history));

    // What the chart is, behind its info button: the caption, then one sentence per disclosure. As one
    // plain string it also describes the button, so a screen reader hears it on focus.
    private IReadOnlyList<string> ChartAboutLines =>
        [ChartCaption, .. new[] { CompositionNote, UnderstatedNote, RevaluedNote }.OfType<string>()];

    // The caption carries no full stop of its own; the notes are sentences and do.
    private string ChartAboutText => string.Join(" ", [$"{ChartCaption}.", .. ChartAboutLines.Skip(1)]);

    // The property share of the latest figure, in text (issue #215 state 2). Null unless properties
    // contribute to the last point.
    private string? CompositionNote => DashboardFigures.CompositionNote(_history, FormatChartMoney);

    // V15: the delta is an absolute money difference, and it renders only when both endpoints are
    // fully measured AND actually contributed. A revalued endpoint is a real movement and does not
    // withhold it — the component applies the partial half itself, so this is the contributing half.
    // A property-only series contributes through its properties (issue #215 AC8).
    private bool ChartShowsDelta =>
        _chartSeries.Count > 1
        && DashboardFigures.Contributes(HistoryPoints[0], HistoryIncludesProperties)
        && DashboardFigures.Contributes(HistoryPoints[^1], HistoryIncludesProperties);

    private string? ChartDeltaSuffix => FirstPointLabel is { } first ? $"since {first}" : null;

    private bool DeltaWithheldByAnUnderstatedEndpoint =>
        _chartSeries.Count > 1
        && (_chartSeries[0].Kind == OdsLinePointKind.Partial
            || _chartSeries[^1].Kind == OdsLinePointKind.Partial);

    private IReadOnlyList<string> LabelsWhere(Func<NetWorthHistoryPoint, bool> predicate) =>
        [.. _chartSeries
            .Zip(HistoryPoints)
            .Where(pair => predicate(pair.Second))
            .Select(pair => pair.First.Label)];

    // Every condition the markers show is also stated in text: the markers rest on shape and stroke,
    // and a reader who cannot see the plot gets neither.
    private string? UnderstatedNote => DashboardFigures.UnderstatedNote(
        LabelsWhere(point => DashboardFigures.IsUnderstated(point, HistoryIncludesProperties)),
        _history?.UnconvertedAccounts ?? [],
        DashboardFigures.IncludedUnconvertedProperties(_history),
        DeltaWithheldByAnUnderstatedEndpoint);

    private bool AnyRevaluedByAccount => HistoryPoints.Any(DashboardFigures.IsRevaluedByAccount);

    private bool AnyRevaluedByProperty =>
        HistoryPoints.Any(point => DashboardFigures.IsRevaluedByProperty(point, HistoryIncludesProperties));

    private string? RevaluedNote => DashboardFigures.RevaluedNote(
        LabelsWhere(point => DashboardFigures.IsRevaluedByAccount(point)
                             || DashboardFigures.IsRevaluedByProperty(point, HistoryIncludesProperties)),
        AnyRevaluedByAccount,
        AnyRevaluedByProperty);

    // The chart table's State text names the same member kind as the notes, so the two never
    // disagree. Null (the component's own wording) when the history did not include properties.
    private string? ChartPartialDescription => HistoryIncludesProperties
        ? DashboardFigures.PartialDescription(
            (_history?.UnconvertedAccounts.Count ?? 0) > 0,
            DashboardFigures.IncludedUnconvertedProperties(_history).Count > 0)
        : null;

    private string? ChartRevaluedDescription => HistoryIncludesProperties
        ? DashboardFigures.RevaluedDescription(AnyRevaluedByAccount, AnyRevaluedByProperty)
        : null;

    // ── Problem rollup ──
    // The server reports accounts and properties it could not convert into the main currency; each
    // one contributed 0, so the headline figure is understated and the reader has to be told.
    // Surfaced through the canonical PageHeader rollup rather than a bespoke banner. Information rows
    // (unvalued properties) ride in the same panel, grouped apart from the
    // warnings only when both kinds are present.
    private IReadOnlyCollection<PageHeaderProblem> HeaderProblems => DashboardFigures.GroupProblems(HeaderProblemRows);

    private string ProblemsLabel => DashboardFigures.ProblemsLabel(HeaderProblems);

    private IReadOnlyList<PageHeaderProblem> HeaderProblemRows
    {
        get
        {
            if (!_canReadAccounts || _isLoadingAccounts)
            {
                return [];
            }

            if (_totals is null)
            {
                return
                [
                    new PageHeaderProblem
                    {
                        Severity = PageHeaderSeverity.Warning,
                        Message = "Net worth could not be calculated. Totals are unavailable right now.",
                        Where = "Dashboard header and chart",
                    },
                ];
            }

            var problems = new List<PageHeaderProblem>();

            if (_currencyFormatIsDegraded)
            {
                problems.Add(new PageHeaderProblem
                {
                    Severity = PageHeaderSeverity.Warning,
                    Message = $"Currency details for {_mainCurrencyCode} could not be loaded, so amounts "
                        + "are shown with the currency code instead of its symbol.",
                    Where = "Dashboard header and chart",
                });
            }

            // Every producer runs: there is no early return once one of them has nothing to say.
            var main = _totals.MainCurrencyCode;
            problems.AddRange(
                _totals.UnconvertedAccounts.Select(account => new PageHeaderProblem
                {
                    Severity = PageHeaderSeverity.Warning,
                    Lead = account.Name,
                    Message = DashboardFigures.UnconvertedMessage(account.CurrencyCode, main),
                    Where = "Accounts",
                    ViewLabel = "Accounts",
                    OnView = NavigateTo("accounts"),
                }));

            problems.AddRange(
                DashboardFigures.IncludedUnconvertedProperties(_totals).Select(property => new PageHeaderProblem
                {
                    Severity = PageHeaderSeverity.Warning,
                    Lead = property.Name,
                    Message = DashboardFigures.UnconvertedPropertyMessage(property.CurrencyCode, main),
                    Where = "Properties",
                    ViewLabel = "Properties",
                    OnView = NavigateTo("properties"),
                }));

            if (DashboardFigures.UnvaluedMessage(_totals) is { } unvalued)
            {
                problems.Add(new PageHeaderProblem
                {
                    Severity = PageHeaderSeverity.Information,
                    Message = unvalued,
                    Where = "Properties",
                    ViewLabel = "Properties",
                    OnView = NavigateTo("properties"),
                });
            }

            return problems;
        }
    }

    private EventCallback NavigateTo(string route) =>
        EventCallback.Factory.Create(this, () => NavigationManager.NavigateTo(route));

    // ── Recent transactions (eight newest) ──
    private IReadOnlyList<ExistingTransaction> RecentTransactions =>
        _transactions.OrderByDescending(t => t.TimeStamp).Take(8).ToList();

    private IReadOnlyList<OdsTableColumn<ExistingTransaction>> Columns =>
    [
        new() { Key = "icon", HeaderText = "", Width = "56px", Cell = IconCell },
        new() { Key = "description", HeaderText = "Description", Cell = DescriptionCell },
        new() { Key = "tag", HeaderText = "Tag", Cell = TagCell },
        new() { Key = "status", HeaderText = "Status", Cell = StatusCell },
        new() { Key = "amount", HeaderText = "Amount", Align = OdsAlign.End, Cell = AmountCell },
        new() { Key = "date", HeaderText = "Date", Align = OdsAlign.End, Cell = DateCell },
    ];

    private static bool IsIncome(ExistingTransaction txn) => txn.Amount >= 0;

    private static OdsChipTone StatusTone(TransactionStatus status) => status switch
    {
        TransactionStatus.Approved => OdsChipTone.Income,
        TransactionStatus.Flagged => OdsChipTone.Expense,
        _ => OdsChipTone.Info,
    };

    // Compact y-axis label, e.g. "52k NOK", in the currency the chart's series was requested in. The
    // code trails, as it does on every money figure, so the axis names its own denomination.
    private string KLabel(decimal v) => DashboardFigures.AxisLabel(v, HistoryCurrency);

    // The header figure and the donuts are converted server-side into the user's main currency, so they
    // are written in that currency's code and decimals. The chart uses FormatChartMoney below.
    private string FormatMoney(decimal value) =>
        OdsMoney.Format(value, _mainCurrencyCode, _mainCurrencyMinorUnits ?? OdsMoney.DefaultMinorUnits);

    // The chart's figures are in the currency its series was requested in: the main currency's own
    // decimals when that is it, otherwise the chosen currency's from the reference data.
    private string FormatChartMoney(decimal value) => FormatIn(HistoryCurrency, value);

    // Money in a given currency: the main currency's own decimals when that is it, otherwise that currency's
    // from the reference data.
    private string FormatIn(string currencyCode, decimal value) =>
        string.Equals(currencyCode, _mainCurrencyCode, StringComparison.OrdinalIgnoreCase)
            ? FormatMoney(value)
            : OdsMoney.Format(value, currencyCode,
                _minorUnitsByCode.TryGetValue(currencyCode, out var units) ? units : OdsMoney.DefaultMinorUnits);

    // A per-transaction amount is in its ACCOUNT's own currency, which is not necessarily the main
    // one, and nothing converts it here — so the row names that currency rather than the main one.
    // It is presented as signed: the direction is the point of the row, and a bare positive would
    // read as an ordinary total.
    // The rule itself lives in DashboardFigures, where it is testable without a renderer: this page
    // early-returns off the browser without reading IRenderInteractivity, so anything left inline here
    // is reachable only by reading it.
    private string FormatSignedMoney(decimal value, string? currencyCode) =>
        DashboardFigures.TransactionAmount(value, currencyCode, _minorUnitsByCode);

    // Matches the API's own fallback when no main-currency preference is set.
    private const string DefaultMainCurrency = "NOK";

    // The currency the whole page is denominated in, resolved from the user's preference before any
    // call goes out — so the totals request, the history request and the formatting all name the same
    // one, and a failure in any of them cannot change the others' denomination.
    private string _mainCurrencyCode = DefaultMainCurrency;

    private static string FirstNameFrom(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var local = raw.Split('@')[0];
        var first = local.Split('.', '_', '-', ' ').FirstOrDefault(p => p.Length > 0);
        if (string.IsNullOrEmpty(first))
        {
            return string.Empty;
        }

        return char.ToUpperInvariant(first[0]) + first[1..];
    }
}
