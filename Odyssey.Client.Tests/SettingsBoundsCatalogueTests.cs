using System.Reflection;
using Odyssey.Dtos.Application;
using Odyssey.Client.Pages;
using Odyssey.Dtos;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// AC 22(c) — the <strong>fourth end</strong> of a shared bound pair (issue #437 Goal 4).
///
/// <para>
/// A single <see cref="SystemSettingsBounds"/> pair serves four consumers: the <c>[Range]</c> on the
/// write DTO, the registry descriptor, the read-path clamp in the domain lookups, and this catalogue's
/// <c>Min</c>/<c>Max</c> — which the rendered control's bound AND the page's own range check both
/// resolve from. The server-side guard ties the first three together; a client row could still hold a
/// literal that silently disagrees with all of them.
/// </para>
///
/// <para>
/// A reflection test rather than a source lint, deliberately. <c>Odyssey.Client</c> grants
/// <c>InternalsVisibleTo</c> to this assembly, and a text lint could not express the selector anyway:
/// <c>Field: nameof(SystemSettingsUpdate.X)</c> only becomes "X is an <c>int?</c>" by reflecting over
/// the DTO. It cannot see a literal that <em>coincidentally</em> equals the constant — constants inline
/// — but drift is the property worth guarding, and value equality catches drift the moment either end
/// moves.
/// </para>
/// </summary>
public class SettingsBoundsCatalogueTests
{
    private static IReadOnlyList<Settings.SettingItem> NumericRows =>
        Settings.AllItems
            .Where(item => item.Field is not null)
            .Where(item => typeof(SystemSettingsUpdate)
                .GetProperty(item.Field!, BindingFlags.Public | BindingFlags.Instance)?.PropertyType
                == typeof(int?))
            .ToList();

    private static int Bound(string field, string end)
    {
        var constant = typeof(SystemSettingsBounds)
            .GetField(field + end, BindingFlags.Public | BindingFlags.Static);

        Assert.True(constant is not null, $"SystemSettingsBounds.{field}{end} does not exist.");
        return (int)constant!.GetRawConstantValue()!;
    }

    /// <summary>
    /// Scope, stated rather than implied: 68 int rows since issue #665 added the nearest weather point cutoff; 67 with the news per-fetch item cap; 65 int rows since issue #606 added the news full-article page size cap; 59 int rows since issue #521 added the calendar link cap (58 since issue #508
    /// added the two news OPML import caps, 56 before,
    /// since issue #473 added the eight News caps; 48 before that; 46 of 54 numeric rows, 45 of 53 before issue
    /// #409 added the background-job run retention, 44 of 52 before issue
    /// #346 added the file-storage deletion grace, 43 of 51 before issue
    /// #349 added the exchange-rate sync interval, 41 of 49 before issue #348 added the weather
    /// refresh interval and tracked cap, 40 of 48 before issue
    /// #167 added the per-property smart-tag cap, 45 of 53 before the
    /// standalone insurance-policy feature was removed with its five knobs; 48 of 56 before the
    /// standalone subscriptions feature went with its three summary limits; 47 of 55 before issue #166
    /// added the per-contract smart-tag cap, 44 of 52 before the Contracts summary gained its two
    /// windows and its next-charge row cap, 43 of 51 before issue #135 added the per-contract term
    /// cap).
    /// The eight <c>CapacityLimit?</c> rows are correctly excluded by the
    /// <c>int?</c> selector — their properties carry no <c>[Range]</c> at all, so their
    /// <c>Min: 1, Max: 1_000_000</c> is a client-only invention with no server end to name.
    /// </summary>
    [Fact]
    public void The_guard_covers_every_int_row()
    {
        // 71 since issue #696 added the alert and air-quality intervals and the feed backfill limit.
        Assert.Equal(71, NumericRows.Count);
        Assert.Equal(
            8,
            Settings.AllItems.Count(item => item.Control == Settings.SettingControl.Capacity));
    }

    /// <summary>
    /// Every <c>int?</c> row resolves its <c>Min</c>/<c>Max</c> from the shared pair.
    ///
    /// <para>
    /// <strong>Carve-out:</strong> a row declaring <c>MaxFrom</c> is exempt from the <c>Max</c> half,
    /// and one declaring <c>MinFrom</c> from the <c>Min</c> half. Those rows resolve their effective
    /// bound from a server-published ceiling or floor at runtime; the static value is the
    /// null-<c>_dto</c> load-phase fallback, pinned to that ceiling rather than to the <c>[Range]</c>.
    /// For two of them it deliberately disagrees — <c>photoMaxLinksPerKind</c> holds 50 and
    /// <c>photoMaxAlbumMembers</c> 1000 against a <c>[Range](1, 100000)</c>, because both are
    /// tighten-only caps whose real bound is a compile-time constant. Without the carve-out an
    /// implementer must either widen those controls 2000-fold until the DTO lands — destroying a
    /// documented invariant — or ship the guard red.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_int_row_resolves_its_bounds_from_the_shared_pair()
    {
        var offenders = new List<string>();

        foreach (var item in NumericRows)
        {
            var field = item.Field!;

            if (item.MaxFrom is null && item.Max != Bound(field, "Max"))
            {
                offenders.Add($"{item.Key}.Max = {item.Max}, expected {Bound(field, "Max")}");
            }

            if (item.MinFrom is null && item.Min != Bound(field, "Min"))
            {
                offenders.Add($"{item.Key}.Min = {item.Min}, expected {Bound(field, "Min")}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Catalogue rows whose static bound disagrees with SystemSettingsBounds — the control would "
            + "offer a value the server rejects, or refuse one it accepts: " + string.Join("; ", offenders));
    }

    /// <summary>
    /// The exempted rows keep one assertion, in the direction the carve-out permits: the load-phase
    /// fallback must lie INSIDE its pair.
    ///
    /// <para>
    /// After the carve-out nothing else checks it in either direction, and it is what
    /// <c>MaxFor</c>/<c>MinFor</c> return for the whole load phase and whenever the DTO is null. A
    /// fallback edited outside the legal range would render an illegal <c>max</c> on the control and
    /// drive the page's own range check against a bound the server rejects. Equality against the real
    /// ceiling is unavailable here — <c>RequestCapCeilings</c> lives in <c>Odyssey.Api</c> and is
    /// injected — so containment is the strongest available assertion that does not re-impose the
    /// equality the carve-out exists to avoid.
    /// </para>
    /// </summary>
    [Fact]
    public void An_exempted_rows_load_phase_fallback_stays_inside_its_pair()
    {
        var exempt = NumericRows.Where(item => item.MaxFrom is not null || item.MinFrom is not null).ToList();
        // 11 since issue #556's podcast episode size cap, bounded by its own derived ceiling.
        Assert.Equal(11, exempt.Count);

        foreach (var item in exempt)
        {
            var field = item.Field!;
            var min = Bound(field, "Min");
            var max = Bound(field, "Max");

            if (item.MaxFrom is not null)
            {
                Assert.InRange(item.Max, min, max);
            }

            if (item.MinFrom is not null)
            {
                Assert.InRange(item.Min, min, max);
            }
        }
    }

    /// <summary>
    /// The inverse assertion, which is the omission that would actually hurt: every row whose field has
    /// a published ceiling or floor on the read DTO must declare the matching <c>MaxFrom</c>/
    /// <c>MinFrom</c>.
    ///
    /// <para>
    /// Without it, a server that publishes a ceiling reaches a control that ignores it — the row offers
    /// the wide <c>[Range]</c> and the save is rejected by a bound the field never warned about. That is
    /// the exact defect <c>MinFrom</c> was added for.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_row_with_a_published_bound_declares_the_matching_resolver()
    {
        var offenders = new List<string>();

        foreach (var item in NumericRows)
        {
            var hasCeiling = typeof(SystemSettingsDto).GetProperty(item.Field + "Ceiling") is not null;
            var hasFloor = typeof(SystemSettingsDto).GetProperty(item.Field + "Floor") is not null;

            if (hasCeiling && item.MaxFrom is null)
            {
                offenders.Add($"{item.Key} has a published ceiling but no MaxFrom");
            }

            if (hasFloor && item.MinFrom is null)
            {
                offenders.Add($"{item.Key} has a published floor but no MinFrom");
            }
        }

        Assert.True(offenders.Count == 0,
            "Rows ignoring a bound the server publishes — the control offers a value the API rejects: "
            + string.Join("; ", offenders));
    }
}
