using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Odyssey.Context.ModelConfiguration;

// Weather (issue #348 §4; re-keyed onto weather points by issue #387 §4). The settings-shaped tables (sites,
// schedule, stations) cascade with their point. The three bulk tables (runs, observations, days) reference the
// point with RESTRICT, so a point delete must go through the batched purger and can never become one unbounded
// cascade. WeatherForecastSteps carries the point id denormalized and deliberately no key: it is the largest
// table, and it already cascades with its run.

internal sealed class WeatherPointConfiguration : IEntityTypeConfiguration<WeatherPoint>
{
    public void Configure(EntityTypeBuilder<WeatherPoint> entity)
    {
        // No key to the current site (issue #387 §4, architect finding 1): the site depends on the point, so a
        // key back would be a cycle. The service writes both in one save; a MariaDB test pins the invariant.
        entity.Property(point => point.PurgeMode).HasConversion<int?>();

        entity.ToTable(tb =>
        {
            tb.HasCheckConstraint("CK_WeatherPoints_CurrentSiteVersionPositive", "`CurrentSiteVersion` >= 1");
            tb.HasCheckConstraint("CK_WeatherPoints_PurgeModeWithFence", "(`PurgeStartedAt` IS NULL) = (`PurgeMode` IS NULL)");
        });
    }
}

internal sealed class WeatherPointSiteConfiguration : IEntityTypeConfiguration<WeatherPointSite>
{
    public void Configure(EntityTypeBuilder<WeatherPointSite> entity)
    {
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(site => site.WeatherPointId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.ToTable(tb =>
            tb.HasCheckConstraint("CK_WeatherPointSites_VersionPositive", "`SiteVersion` >= 1"));
    }
}

internal sealed class WeatherPointScheduleConfiguration : IEntityTypeConfiguration<WeatherPointSchedule>
{
    public void Configure(EntityTypeBuilder<WeatherPointSchedule> entity)
    {
        entity.HasOne<WeatherPoint>()
            .WithOne()
            .HasForeignKey<WeatherPointSchedule>(schedule => schedule.WeatherPointId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.Property(schedule => schedule.ForecastFailureKind).HasConversion<int?>();
        entity.Property(schedule => schedule.ObservationFailureKind).HasConversion<int?>();
    }
}

internal sealed class WeatherStationConfiguration : IEntityTypeConfiguration<WeatherStation>
{
    public void Configure(EntityTypeBuilder<WeatherStation> entity)
    {
        // A station is a setting of the point, not history: it goes with the point.
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(station => station.WeatherPointId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.Property(station => station.Group).HasConversion<int>();
        entity.ToTable(tb => tb.HasCheckConstraint("CK_WeatherStations_GroupKnown", "`Group` IN (0, 1, 2, 3)"));
    }
}

internal sealed class WeatherForecastRunConfiguration : IEntityTypeConfiguration<WeatherForecastRun>
{
    public void Configure(EntityTypeBuilder<WeatherForecastRun> entity)
    {
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(run => run.WeatherPointId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasMany(run => run.Steps)
            .WithOne()
            .HasForeignKey(step => step.WeatherForecastRunId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.Property(run => run.Provider).HasConversion<int>();
        entity.ToTable(tb => tb.HasCheckConstraint("CK_WeatherForecastRuns_ProviderKnown", "`Provider` IN (1)"));
    }
}

internal sealed class WeatherObservationConfiguration : IEntityTypeConfiguration<WeatherObservation>
{
    public void Configure(EntityTypeBuilder<WeatherObservation> entity)
    {
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(observation => observation.WeatherPointId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.Property(observation => observation.Provider).HasConversion<int>();
    }
}

internal sealed class WeatherDayConfiguration : IEntityTypeConfiguration<WeatherDay>
{
    public void Configure(EntityTypeBuilder<WeatherDay> entity)
    {
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(day => day.WeatherPointId)
            .OnDelete(DeleteBehavior.Restrict);

        // A derived row exists only to carry one half or the other; an empty one is a rebuild bug.
        entity.ToTable(tb => tb.HasCheckConstraint(
            "CK_WeatherDays_HasData", "`ForecastCoverageHours` IS NOT NULL OR `ObservedFetchedAtUtc` IS NOT NULL"));
    }
}

internal sealed class WeatherPointHistoryWindowConfiguration : IEntityTypeConfiguration<WeatherPointHistoryWindow>
{
    public void Configure(EntityTypeBuilder<WeatherPointHistoryWindow> entity)
    {
        // A window is a setting of its point (issue #436 §4.1).
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(window => window.WeatherPointId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.ToTable(tb => tb.HasCheckConstraint(
            "CK_WeatherPointHistoryWindows_Order", "`ToDate` IS NULL OR `ToDate` >= `FromDate`"));
    }
}

internal sealed class WeatherObservationCoverageConfiguration : IEntityTypeConfiguration<WeatherObservationCoverage>
{
    public void Configure(EntityTypeBuilder<WeatherObservationCoverage> entity)
    {
        entity.ToTable("WeatherObservationCoverages", tb => tb.HasCheckConstraint(
            "CK_WeatherObservationCoverages_Order", "`ToDate` >= `FromDate`"));

        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(coverage => coverage.WeatherPointId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class WeatherObservationStationConfiguration : IEntityTypeConfiguration<WeatherObservationStation>
{
    public void Configure(EntityTypeBuilder<WeatherObservationStation> entity)
    {
        // Public reference data shared by every point (issue #657 §4): no keys in or out, so neither a point delete
        // nor a purge can be blocked by it or reach into it.
        entity.ToTable(tb =>
        {
            // The IS NOT NULL terms matter: a CHECK passes when it is unknown, and BETWEEN on a NULL is unknown.
            tb.HasCheckConstraint("CK_WeatherObservationStations_Position",
                "(`Latitude` IS NULL AND `Longitude` IS NULL) OR (`Latitude` IS NOT NULL AND `Longitude` IS NOT NULL AND `Latitude` BETWEEN -90 AND 90 AND `Longitude` BETWEEN -180 AND 180)");
            tb.HasCheckConstraint("CK_WeatherObservationStations_Placeholder",
                "`FetchedAtUtc` IS NOT NULL OR (`Name` IS NULL AND `Municipality` IS NULL AND `Latitude` IS NULL AND `Longitude` IS NULL AND `AltitudeMeters` IS NULL)");
        });
    }
}

// Weather point feeds (issue #696 §4). The small settings-shaped tables (schedules, archive coverage) cascade with the
// point and the references with their alert; the three bulk tables (alerts, astronomy days, air-quality steps)
// reference the point with RESTRICT, so a point delete goes through the batched purger.

internal sealed class WeatherFeedScheduleConfiguration : IEntityTypeConfiguration<WeatherFeedSchedule>
{
    public void Configure(EntityTypeBuilder<WeatherFeedSchedule> entity)
    {
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(schedule => schedule.WeatherPointId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.Property(schedule => schedule.Kind).HasConversion<int>();
        entity.Property(schedule => schedule.FailureKind).HasConversion<int?>();
        entity.Property(schedule => schedule.BackfillFailureKind).HasConversion<int?>();
        entity.ToTable(tb =>
        {
            tb.HasCheckConstraint("CK_WeatherFeedSchedules_KindKnown", "`Kind` IN (1, 2, 3, 4)");
            tb.HasCheckConstraint("CK_WeatherFeedSchedules_CountersNonNegative",
                "`ConsecutiveFailures` >= 0 AND `BackfillConsecutiveFailures` >= 0 AND `BackfillRequestsUsed` >= 0");
        });
    }
}

internal sealed class WeatherAlertArchiveMonthConfiguration : IEntityTypeConfiguration<WeatherAlertArchiveMonth>
{
    public void Configure(EntityTypeBuilder<WeatherAlertArchiveMonth> entity)
    {
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(month => month.WeatherPointId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.ToTable(tb => tb.HasCheckConstraint("CK_WeatherAlertArchiveMonths_FirstOfMonth", "DAYOFMONTH(`Period`) = 1"));
    }
}

internal sealed class WeatherAlertConfiguration : IEntityTypeConfiguration<WeatherAlert>
{
    public void Configure(EntityTypeBuilder<WeatherAlert> entity)
    {
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(alert => alert.WeatherPointId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasMany(alert => alert.References)
            .WithOne()
            .HasForeignKey(reference => reference.WeatherAlertId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.Property(alert => alert.MessageType).HasConversion<int>();
        entity.Property(alert => alert.GeographicDomain).HasConversion<int?>();
        entity.Property(alert => alert.Source).HasConversion<int>();
        entity.ToTable(tb =>
        {
            tb.HasCheckConstraint("CK_WeatherAlerts_MessageTypeKnown", "`MessageType` IN (1, 2, 3)");
            tb.HasCheckConstraint("CK_WeatherAlerts_AwarenessLevel", "`AwarenessLevel` BETWEEN 1 AND 4");
            tb.HasCheckConstraint("CK_WeatherAlerts_SourceKnown", "`Source` IN (1, 2)");
            tb.HasCheckConstraint("CK_WeatherAlerts_DomainKnown", "`GeographicDomain` IS NULL OR `GeographicDomain` IN (1, 2)");
            tb.HasCheckConstraint("CK_WeatherAlerts_Language", "`Language` IN ('en', 'no')");
        });
    }
}

internal sealed class WeatherAstronomyDayConfiguration : IEntityTypeConfiguration<WeatherAstronomyDay>
{
    public void Configure(EntityTypeBuilder<WeatherAstronomyDay> entity)
    {
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(day => day.WeatherPointId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.ToTable(tb =>
        {
            tb.HasCheckConstraint("CK_WeatherAstronomyDays_HasHalf", "`SunFetchedAtUtc` IS NOT NULL OR `MoonFetchedAtUtc` IS NOT NULL");
            tb.HasCheckConstraint("CK_WeatherAstronomyDays_MoonPhase", "`MoonPhaseDeg` IS NULL OR (`MoonPhaseDeg` >= 0 AND `MoonPhaseDeg` < 360)");
        });
    }
}

internal sealed class WeatherAirQualityStepConfiguration : IEntityTypeConfiguration<WeatherAirQualityStep>
{
    public void Configure(EntityTypeBuilder<WeatherAirQualityStep> entity)
    {
        entity.HasOne<WeatherPoint>()
            .WithMany()
            .HasForeignKey(step => step.WeatherPointId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
