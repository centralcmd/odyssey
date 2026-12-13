using System.Globalization;
using Microsoft.AspNetCore.Components;
using Odyssey.Client.Components;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>The net-worth chart's table view: a row per point, newest first, sortable and paged in the browser.</summary>
public partial class NetWorthTable
{
    internal const string DateKey = "date";
    internal const string NetKey = "net";
    internal const string AssetsKey = "assets";
    internal const string LiabilitiesKey = "liabilities";
    internal const string StateKey = "state";

    /// <summary>The series' points, oldest first, as the history read returns them.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<NetWorthHistoryPoint> Points { get; set; } = [];

    /// <summary>The resolution the points were sampled at: it names the period column and each period.</summary>
    [Parameter] public NetWorthInterval Interval { get; set; } = NetWorthHistoryQuery.DefaultInterval;

    /// <summary>The currency the series is in, named in each figure column's header.</summary>
    [Parameter, EditorRequired] public string Currency { get; set; } = "";

    /// <summary>Whether the figures include properties — what decides a point's state, as on the chart.</summary>
    [Parameter] public bool PropertiesIncluded { get; set; }

    /// <summary>Writes a figure alone, in the currency's own decimals (the code is in the header).</summary>
    [Parameter, EditorRequired] public Func<decimal, string> Format { get; set; } = n => n.ToString(CultureInfo.InvariantCulture);

    private OdsTableSort _sort = new(DateKey, OdsSortDirection.Desc);
    private int _page = 1;
    private int _pageSize = OdsPageSizes.Default[0];
    private string? _resetKey;

    protected override void OnParametersSet()
    {
        // A new range, resolution or currency starts again at page 1.
        var key = $"{(Points.Count > 0 ? Points[0].Date : default):yyyy-MM-dd}:{Points.Count}:{Interval}:{Currency}";
        if (key != _resetKey)
        {
            _resetKey = key;
            _page = 1;
        }
    }

    private string Caption => $"Net worth, assets and liabilities by {PeriodHeader(Interval).ToLowerInvariant()}, in {Currency}";

    private int Size => _pageSize == OdsPageSizes.All ? Math.Max(Points.Count, 1) : _pageSize;

    private int CurrentPage => Math.Min(_page, Math.Max(1, (int)Math.Ceiling(Points.Count / (double)Size)));

    private IReadOnlyList<NetWorthHistoryPoint> PageRows =>
        Sorted(Points, _sort, PropertiesIncluded).Skip((CurrentPage - 1) * Size).Take(Size).ToList();

    private string StateText(NetWorthHistoryPoint point) => StateOf(point, PropertiesIncluded);

    /// <summary>What a point's State cell says; a measured point says nothing.</summary>
    internal static string StateOf(NetWorthHistoryPoint point, bool propertiesIncluded) =>
        DashboardFigures.KindOf(point, propertiesIncluded) switch
        {
            OdsLinePointKind.Partial => "Understated",
            OdsLinePointKind.Revalued => "Revalued",
            _ => string.Empty,
        };

    /// <summary>The rows in <paramref name="sort"/>'s order, ties newest first.</summary>
    internal static List<NetWorthHistoryPoint> Sorted(
        IEnumerable<NetWorthHistoryPoint> points, OdsTableSort sort, bool propertiesIncluded)
    {
        var sign = sort.Dir == OdsSortDirection.Asc ? 1 : -1;
        var rows = points.ToList();
        rows.Sort((a, b) =>
        {
            var by = sort.Key switch
            {
                NetKey => a.NetWorth.CompareTo(b.NetWorth),
                AssetsKey => a.TotalAssets.CompareTo(b.TotalAssets),
                LiabilitiesKey => a.TotalLiabilities.CompareTo(b.TotalLiabilities),
                StateKey => string.CompareOrdinal(StateOf(a, propertiesIncluded), StateOf(b, propertiesIncluded)),
                _ => a.Date.CompareTo(b.Date),
            } * sign;
            return by != 0 ? by : b.Date.CompareTo(a.Date);
        });
        return rows;
    }

    /// <summary>The period column's header: what one row covers.</summary>
    internal static string PeriodHeader(NetWorthInterval interval) => interval switch
    {
        NetWorthInterval.Daily => "Date",
        NetWorthInterval.Weekly => "Week ending",
        NetWorthInterval.Quarterly => "Quarter",
        NetWorthInterval.Yearly => "Year",
        _ => "Month",
    };

    /// <summary>
    /// A point names the period it closes, in full: a point dated on a period boundary (its exclusive end) is the
    /// period before it — 2026-09-01 is "August 2026" — and the newest point, dated part-way through its period,
    /// reads "September 2026 (to date)". The axis's "Sep ’26" repeats each year; the table does not abbreviate.
    /// </summary>
    internal static string PeriodText(DateOnly date, NetWorthInterval interval)
    {
        var closed = interval switch
        {
            NetWorthInterval.Monthly => date.Day == 1,
            NetWorthInterval.Quarterly => date.Day == 1 && (date.Month - 1) % 3 == 0,
            NetWorthInterval.Yearly => date.Day == 1 && date.Month == 1,
            _ => true,
        };
        if (interval is NetWorthInterval.Daily or NetWorthInterval.Weekly)
        {
            return date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        }

        var day = closed ? date.AddDays(-1) : date;
        var name = interval switch
        {
            NetWorthInterval.Quarterly => $"Q{(day.Month - 1) / 3 + 1} {day.Year.ToString(CultureInfo.InvariantCulture)}",
            NetWorthInterval.Yearly => day.ToString("yyyy", CultureInfo.InvariantCulture),
            _ => day.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
        };
        return closed ? name : $"{name} (to date)";
    }

    private void OnSort(string key)
    {
        _sort = _sort.Key == key
            ? _sort with { Dir = _sort.Dir == OdsSortDirection.Asc ? OdsSortDirection.Desc : OdsSortDirection.Asc }
            : new OdsTableSort(key, OdsSortDirection.Desc);
        _page = 1;
    }

    private void OnPageSize(int size)
    {
        _pageSize = size;
        _page = 1;
    }
}
