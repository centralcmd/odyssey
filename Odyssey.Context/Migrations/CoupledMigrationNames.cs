#nullable enable

namespace Odyssey.Context.Migrations;

/// <summary>
/// Every migration NAME that code outside the migrations themselves depends on (issue #581 §3). Each one is
/// matched by suffix (<see cref="Matches"/>) against an id such as <c>20261122104734_AddRecipes</c>.
/// </summary>
/// <remarks>
/// <para>
/// One list, so a rebaseline that deletes a migration also breaks the code that still expects it, loudly.
/// <c>CoupledMigrationNamesTests</c> requires every entry to resolve to exactly one migration that is not the
/// baseline (the baseline inherits the cut migration's id, so a name equal to the cut would still resolve after
/// a squash while the guard behind it silently pointed at the whole schema). A source-lint fails on a migration
/// name written as a literal anywhere else in <c>Odyssey.MigrationService</c> or <c>Odyssey.Core</c>.
/// </para>
/// <para>
/// Adding a coupling: add the constant here and to <see cref="All"/>, and read it from here.
/// </para>
/// </remarks>
public static class CoupledMigrationNames
{
    /// <summary>
    /// The data migration that folds an ingredient's preparation and range into its name and drops both columns
    /// (issue #595). Named by its seam test in <c>Odyssey.IntegrationTests</c>.
    /// </summary>
    public const string RemoveIngredientPreparationAndRange = nameof(RemoveIngredientPreparationAndRange);

    /// <summary>
    /// The station catalogue's data migration (issue #657): placeholders and the per-day station ids. Named by its
    /// seam test in <c>Odyssey.IntegrationTests</c>.
    /// </summary>
    public const string BackfillWeatherObservationStations = nameof(BackfillWeatherObservationStations);

    /// <summary>
    /// Drops the place → weather point link and seeds <c>WeatherNearestMaxDistanceKm</c> (issue #665 §11). Named by the
    /// <c>Odyssey.MigrationService</c> pre-flight that logs how many links it discards, while it is still pending.
    /// </summary>
    public const string DropLocationWeatherPointLinkAddNearestDistance = nameof(DropLocationWeatherPointLinkAddNearestDistance);

    /// <summary>
    /// Moves the document details from the finance attachments onto the file (issue #792 §11). Named by the
    /// <c>Odyssey.MigrationService</c> pre-flight that logs every value it discards, while it is still pending.
    /// </summary>
    public const string AddFileDetails = nameof(AddFileDetails);

    /// <summary>
    /// Every coupling above. It holds only migrations added after the November 2026 rebaseline: every coupling before it
    /// named a migration the baseline folded away, and the code behind each went with it.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = [RemoveIngredientPreparationAndRange, BackfillWeatherObservationStations, DropLocationWeatherPointLinkAddNearestDistance, AddFileDetails];

    /// <summary>Whether <paramref name="migrationId"/> is the migration named <paramref name="name"/>.</summary>
    public static bool Matches(string migrationId, string name) =>
        migrationId.EndsWith("_" + name, StringComparison.Ordinal);
}
