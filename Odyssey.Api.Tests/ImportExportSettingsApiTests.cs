using System.Net;
using System.Net.Http.Json;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// HTTP-level coverage for the sixteen import/export volume caps added to
/// <c>GET</c>/<c>PUT /api/system-settings</c> and the new <c>GET /api/import-limits</c> endpoint
/// (issue #343 §16, extended post-#343 with a per-surface export size cap and a Tasks export row
/// cap): contract semantics (the tri-state <see cref="CapacityLimit"/> shape, per-surface size
/// ranges, the round-trip rule, the round trip being a no-op), the claim split between count and
/// size caps, and the effective-limits endpoint's shape/auth.
/// </summary>
public class ImportExportSettingsApiTests(ImportExportSettingsApiTests.Host host) : SharedApiHostTests<ImportExportSettingsApiTests.Host>(host)
{
    private const string ActorUserId = "import-export-settings-actor-id";
    private const string SettingsPath = "/api/system-settings";
    private const string LimitsPath = "/api/import-limits";

    private static readonly string[] FullAccess =
    [
        PermissionClaims.SystemSettingsRead, PermissionClaims.SystemSettingsUpdate, PermissionClaims.SystemSettingsSecurityUpdate,
    ];

    private static readonly string[] CountOnly =
        [PermissionClaims.SystemSettingsRead, PermissionClaims.SystemSettingsUpdate];

    private static readonly string[] SizeOnly =
        [PermissionClaims.SystemSettingsRead, PermissionClaims.SystemSettingsSecurityUpdate];

    // ── Contract semantics (AC 12-16) ───────────────────────────────────────────

    [Fact]
    public async Task Put_OmittingCountField_LeavesStoredValueAndUpdatedAtUnchanged()
    {
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        // First write establishes a known, non-default value.
        (await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            ContactVCardMaxExportRows = new CapacityLimit { Value = 12345 },
        })).EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var before = await context.SystemSettings.AsNoTracking()
            .SingleAsync(s => s.Key == SystemSettingsKeys.ContactVCardMaxExportRows);

        // A second, unrelated PUT omits the field entirely (null) — must not touch it.
        (await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            ContractMaxSummaryContracts = 42,
        })).EnsureSuccessStatusCode();

        var after = await context.SystemSettings.AsNoTracking()
            .SingleAsync(s => s.Key == SystemSettingsKeys.ContactVCardMaxExportRows);
        Assert.Equal(before.Value, after.Value);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
    }

    [Fact]
    public async Task Put_CapacityLimitWithBothUnlimitedAndValue_ReturnsBadRequest_PersistsNothing()
    {
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        var response = await client.PutAsync(SettingsPath, JsonContent.Create(new
        {
            contactVCardMaxExportRows = new { unlimited = true, value = 500 },
        }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        Assert.Empty(await context.SystemSettings.ToListAsync());
    }

    [Fact]
    public async Task Put_CapacityLimitWithNeitherUnlimitedNorValue_ReturnsBadRequest()
    {
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        var response = await client.PutAsync(SettingsPath, JsonContent.Create(new
        {
            contactVCardMaxExportRows = new { unlimited = false },
        }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(10240, HttpStatusCode.OK)] // 10 GB, the task ceiling
    [InlineData(10241, HttpStatusCode.BadRequest)]
    public async Task Put_TaskJournalAndCalendarSizeFields_AcceptUpTo10Gb(int megabytes, HttpStatusCode expected)
    {
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        // Issue #516 AC 7: the calendar pair goes to 10 GB too, because its export and import stream.
        var calendarImport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate { CalendarIcsMaxImportMegabytes = megabytes });
        var calendarExport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate { CalendarIcsMaxExportMegabytes = megabytes });
        Assert.Equal(expected, calendarImport.StatusCode);
        Assert.Equal(expected, calendarExport.StatusCode);

        var import = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate { TaskIcsMaxImportMegabytes = megabytes });
        var export = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate { TaskIcsMaxExportMegabytes = megabytes });
        var journalImport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate { JournalIcsMaxImportMegabytes = megabytes });
        var journalExport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate { JournalIcsMaxExportMegabytes = megabytes });

        Assert.Equal(expected, import.StatusCode);
        Assert.Equal(expected, export.StatusCode);
        Assert.Equal(expected, journalImport.StatusCode);
        Assert.Equal(expected, journalExport.StatusCode);
    }

    [Theory]
    [InlineData(50, false)] // the shipped default
    [InlineData(51, true)]
    public async Task Put_CalendarEventLinkCap_WarnsAboveTheShippedDefault(int cap, bool warns)
    {
        // The design system's row advisory for the per-event attachment cap: a series delete copies its links onto
        // every past occurrence it keeps, so raising the cap raises that copy. An advisory, never a refusal.
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        var response = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate { CalendarEventMaxLinksPerKind = cap });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = (await response.Content.ReadFromJsonAsync<SystemSettingsDto>())!;
        const string field = nameof(SystemSettingsUpdate.CalendarEventMaxLinksPerKind);
        if (warns)
        {
            Assert.Contains("above the shipped default of 50", dto.Warnings[field]);
            Assert.Contains("every past occurrence it keeps", dto.Warnings[field]);
        }
        else
        {
            Assert.DoesNotContain(field, dto.Warnings.Keys);
        }
    }

    [Theory]
    [InlineData(1024, false)]
    [InlineData(1025, true)]
    [InlineData(10240, true)] // the shipped default itself warns: the old 1 GB ceiling is the threshold
    public async Task Put_CalendarSizeFields_WarnAboutTheirOwnCostAbove1024Mb(int megabytes, bool warns)
    {
        // Issue #516 AC 7 / FN1: an advisory, never a refusal — the write still succeeds.
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        var response = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            CalendarIcsMaxImportMegabytes = megabytes,
            CalendarIcsMaxExportMegabytes = megabytes,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = (await response.Content.ReadFromJsonAsync<SystemSettingsDto>())!;
        // Each row names its own cost: the import buffers on the temp disk, the export streams and takes time.
        foreach (var (field, cost) in new[]
        {
            (nameof(SystemSettingsUpdate.CalendarIcsMaxImportMegabytes), "temporary disk"),
            (nameof(SystemSettingsUpdate.CalendarIcsMaxExportMegabytes), "streamed, not buffered"),
        })
        {
            if (warns)
            {
                Assert.Contains(cost, dto.Warnings[field]);
            }
            else
            {
                Assert.DoesNotContain(field, dto.Warnings.Keys);
            }
        }
    }

    [Theory]
    [InlineData(1024)] // at the shared ceiling — succeeds for all eight fields
    [InlineData(1025)] // one above it — rejected for the two contact fields, accepted for task, journal and calendar
    public async Task Put_ContactSizeFields_ShareThe1024MbCeiling_IcsFieldsGoHigher(int megabytes)
    {
        // All four surfaces share the same [1,1024] size range, import and export: pins it for every
        // one of the eight size fields.
        var expected = megabytes <= 1024 ? HttpStatusCode.OK : HttpStatusCode.BadRequest;

        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        var contactsImport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            ContactVCardMaxImportMegabytes = megabytes,
        });
        Assert.Equal(expected, contactsImport.StatusCode);

        var contactsExport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            ContactVCardMaxExportMegabytes = megabytes,
        });
        Assert.Equal(expected, contactsExport.StatusCode);

        var calendarImport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            CalendarIcsMaxImportMegabytes = megabytes,
        });
        Assert.Equal(HttpStatusCode.OK, calendarImport.StatusCode);

        var calendarExport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            CalendarIcsMaxExportMegabytes = megabytes,
        });
        Assert.Equal(HttpStatusCode.OK, calendarExport.StatusCode);

        // The task and journal surfaces carry attached files inline, and the calendar one streams (issue #516), so
        // their pairs are [1, 10240] instead.
        var taskImport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            TaskIcsMaxImportMegabytes = megabytes,
        });
        Assert.Equal(HttpStatusCode.OK, taskImport.StatusCode);

        var taskExport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            TaskIcsMaxExportMegabytes = megabytes,
        });
        Assert.Equal(HttpStatusCode.OK, taskExport.StatusCode);

        var journalImport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            JournalIcsMaxImportMegabytes = megabytes,
        });
        Assert.Equal(HttpStatusCode.OK, journalImport.StatusCode);

        var journalExport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            JournalIcsMaxExportMegabytes = megabytes,
        });
        Assert.Equal(HttpStatusCode.OK, journalExport.StatusCode);
    }

    [Fact]
    public async Task Put_CalendarExportEventsUnlimited_Succeeds_NotCoupledToTheAggregateExportsHardCeiling()
    {
        // CalendarIcsMaxExportEvents must not reject "unlimited" or a value above
        // CalendarIcsService.MaxAggregateExportRows (20,000): this setting does not bound the no-filter
        // whole-calendar download — that download uses the hard-coded constant directly, regardless of this setting (see
        // SystemSettingsService.UpdateAsync's Phase 1b comment) — so this field must behave exactly
        // like every other export count cap, "No limit" included.
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        var unlimited = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            CalendarIcsMaxExportEvents = new CapacityLimit { Unlimited = true },
            CalendarIcsMaxImportEvents = new CapacityLimit { Unlimited = true },
        });
        Assert.Equal(HttpStatusCode.OK, unlimited.StatusCode);

        var aboveTheOldCeiling = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            CalendarIcsMaxExportEvents = new CapacityLimit { Value = 50_000 },
            CalendarIcsMaxImportEvents = new CapacityLimit { Value = 50_000 },
        });
        Assert.Equal(HttpStatusCode.OK, aboveTheOldCeiling.StatusCode);
    }

    [Fact]
    public async Task Put_UnlimitedCount_SetsNoLimit()
    {
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        var response = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            ContactVCardMaxImportEntries = new CapacityLimit { Unlimited = true },
        });

        response.EnsureSuccessStatusCode();
        var dto = await response.Content.ReadFromJsonAsync<SystemSettingsDto>();
        Assert.Null(dto!.ContactVCardMaxImportEntries);
    }

    [Fact]
    public async Task GetThenPut_EveryField_ChangesNoStoredValue_NorUpdatedAt()
    {
        // AC 16: a GET→PUT round trip (adapting int? → CapacityLimit) is a true no-op.
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        // Establish a row for every one of the sixteen fields first (touching only some would leave the
        // rest to be lazily row-created — and hence UpdatedAt-stamped — by the round-trip PUT itself,
        // which is a real but separate "should never happen post-migration" edge case, not what AC 16
        // is testing). Values are deliberately non-default where that's meaningful.
        (await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            ContactVCardMaxExportRows = new CapacityLimit { Value = 100 },
            ContactVCardMaxImportEntries = new CapacityLimit { Value = 200 },
            ContactVCardMaxImportMegabytes = 100,
            ContactVCardMaxExportMegabytes = 100,
            CalendarIcsMaxExportEvents = new CapacityLimit { Value = 500 },
            CalendarIcsMaxImportEvents = new CapacityLimit { Value = 500 },
            CalendarIcsMaxImportMegabytes = 10,
            CalendarIcsMaxExportMegabytes = 10,
            TaskIcsMaxExportTasks = new CapacityLimit { Value = 700 },
            TaskIcsMaxImportTasks = new CapacityLimit { Value = 700 },
            TaskIcsMaxImportMegabytes = 10,
            TaskIcsMaxExportMegabytes = 10,
            JournalIcsMaxExportRows = new CapacityLimit { Value = 300 },
            JournalIcsMaxImportEntries = new CapacityLimit { Value = 400 },
            JournalIcsMaxImportMegabytes = 10,
            JournalIcsMaxExportMegabytes = 10,
        })).EnsureSuccessStatusCode();

        var loaded = (await (await client.GetAsync(SettingsPath)).Content.ReadFromJsonAsync<SystemSettingsDto>())!;

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        // Only the sixteen import/export keys are in scope for AC 16 — unlike these, the original five
        // fields' Apply helpers unconditionally bump UpdatedAt whenever present (pre-existing #349
        // behavior, out of this issue's scope), so they are deliberately left null (untouched) below
        // rather than resent, to keep this test isolated to the property under test.
        var importExportKeys = SystemSettingsKeys.AllKeys.Except(
        [
            SystemSettingsKeys.RequireTwoFactor, SystemSettingsKeys.RegistrationRequireAdminApproval,
            SystemSettingsKeys.EmailRequireConfirmation, SystemSettingsKeys.ContractEndingWindowDays,
            SystemSettingsKeys.ContractMaxSummaryContracts,
        ]).ToList();
        var before = await context.SystemSettings.AsNoTracking()
            .Where(s => importExportKeys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => (s.Value, s.UpdatedAt));

        var roundTrip = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            ContactVCardMaxExportRows = ToCapacity(loaded.ContactVCardMaxExportRows),
            ContactVCardMaxImportEntries = ToCapacity(loaded.ContactVCardMaxImportEntries),
            ContactVCardMaxImportMegabytes = loaded.ContactVCardMaxImportMegabytes,
            ContactVCardMaxExportMegabytes = loaded.ContactVCardMaxExportMegabytes,
            CalendarIcsMaxExportEvents = ToCapacity(loaded.CalendarIcsMaxExportEvents),
            CalendarIcsMaxImportEvents = ToCapacity(loaded.CalendarIcsMaxImportEvents),
            CalendarIcsMaxImportMegabytes = loaded.CalendarIcsMaxImportMegabytes,
            CalendarIcsMaxExportMegabytes = loaded.CalendarIcsMaxExportMegabytes,
            TaskIcsMaxExportTasks = ToCapacity(loaded.TaskIcsMaxExportTasks),
            TaskIcsMaxImportTasks = ToCapacity(loaded.TaskIcsMaxImportTasks),
            TaskIcsMaxImportMegabytes = loaded.TaskIcsMaxImportMegabytes,
            TaskIcsMaxExportMegabytes = loaded.TaskIcsMaxExportMegabytes,
            JournalIcsMaxExportRows = ToCapacity(loaded.JournalIcsMaxExportRows),
            JournalIcsMaxImportEntries = ToCapacity(loaded.JournalIcsMaxImportEntries),
            JournalIcsMaxImportMegabytes = loaded.JournalIcsMaxImportMegabytes,
            JournalIcsMaxExportMegabytes = loaded.JournalIcsMaxExportMegabytes,
        });
        roundTrip.EnsureSuccessStatusCode();

        var after = await context.SystemSettings.AsNoTracking()
            .Where(s => importExportKeys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => (s.Value, s.UpdatedAt));
        Assert.Equal(before, after);
    }

    private static CapacityLimit ToCapacity(int? value) =>
        value is { } finite ? new CapacityLimit { Value = finite } : new CapacityLimit { Unlimited = true };

    // ── Round-trip rule (AC 24-26) ──────────────────────────────────────────────

    [Fact]
    public async Task Put_ExportExceedsImport_ReturnsBadRequest_NamingBothFields_PersistsNothing()
    {
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        // Establish both sides at an equal, consistent baseline first (the default export cap of 2000
        // would otherwise itself violate the round-trip rule against a lone import=1000 write).
        (await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            JournalIcsMaxExportRows = new CapacityLimit { Value = 1000 },
            JournalIcsMaxImportEntries = new CapacityLimit { Value = 1000 },
        })).EnsureSuccessStatusCode();

        var response = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            JournalIcsMaxExportRows = new CapacityLimit { Value = 5000 },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("5000", body);
        Assert.Contains("1000", body);

        // Nothing from the rejected PUT persisted — the export cap is still the baseline "1000", not "5000".
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        Assert.Equal("1000", await context.SystemSettings.AsNoTracking()
            .Where(s => s.Key == SystemSettingsKeys.JournalIcsMaxExportRows)
            .Select(s => s.Value)
            .FirstOrDefaultAsync());
    }

    [Fact]
    public async Task Put_OnlyImportLoweredBelowStoredExport_ReturnsBadRequest()
    {
        // Proves post-write evaluation: only the import side is touched, but the stored export side
        // (unlimited) now exceeds it.
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        var response = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            JournalIcsMaxImportEntries = new CapacityLimit { Value = 100 },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Put_TaskExportExceedsImport_ReturnsBadRequest()
    {
        // The Tasks export row cap carries the same round-trip rule as the other three surfaces.
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        (await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            TaskIcsMaxExportTasks = new CapacityLimit { Value = 1000 },
            TaskIcsMaxImportTasks = new CapacityLimit { Value = 1000 },
        })).EnsureSuccessStatusCode();

        var response = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            TaskIcsMaxExportTasks = new CapacityLimit { Value = 5000 },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Put_EqualValues_Succeeds_AndUnlimitedImportWithFiniteExport_Succeeds()
    {
        var factory = Factory.ForCaller(FullAccess);
        using var client = factory.CreateClient();

        var equal = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            JournalIcsMaxExportRows = new CapacityLimit { Value = 500 },
            JournalIcsMaxImportEntries = new CapacityLimit { Value = 500 },
        });
        equal.EnsureSuccessStatusCode();

        var unlimitedImport = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            JournalIcsMaxExportRows = new CapacityLimit { Value = 999 },
            JournalIcsMaxImportEntries = new CapacityLimit { Unlimited = true },
        });
        unlimitedImport.EnsureSuccessStatusCode();
    }

    // ── Authorization / claim split (AC 17-19) ──────────────────────────────────

    [Fact]
    public async Task Put_UnlimitedCountField_WithoutUpdateClaim_ReturnsForbidden_PersistsNothing()
    {
        // sec F3 / AC 17: the claim check keys off the CapacityLimit object, never `.Value` — a caller
        // sending only {"unlimited": true} (Value null) must still be rejected.
        var factory = Factory.ForCaller([PermissionClaims.SystemSettingsRead]);
        using var client = factory.CreateClient();

        var response = await client.PutAsync(SettingsPath, JsonContent.Create(new
        {
            contactVCardMaxExportRows = new { unlimited = true },
        }));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        Assert.Empty(await context.SystemSettings.ToListAsync());
    }

    [Fact]
    public async Task Put_CountFieldsOnly_SucceedsWithUpdateClaim_SizeFieldRejectedWithoutSecurityClaim()
    {
        var factory = Factory.ForCaller(CountOnly);
        using var client = factory.CreateClient();

        var countsOnly = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            ContactVCardMaxExportRows = new CapacityLimit { Unlimited = true },
            ContactVCardMaxImportEntries = new CapacityLimit { Unlimited = true },
            CalendarIcsMaxExportEvents = new CapacityLimit { Value = 100 },
            CalendarIcsMaxImportEvents = new CapacityLimit { Value = 100 },
            TaskIcsMaxExportTasks = new CapacityLimit { Value = 100 },
            TaskIcsMaxImportTasks = new CapacityLimit { Value = 100 },
            JournalIcsMaxExportRows = new CapacityLimit { Value = 100 },
            JournalIcsMaxImportEntries = new CapacityLimit { Value = 100 },
        });
        countsOnly.EnsureSuccessStatusCode();

        var withSizeField = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            ContactVCardMaxImportMegabytes = 100,
        });
        Assert.Equal(HttpStatusCode.Forbidden, withSizeField.StatusCode);
        var body = await withSizeField.Content.ReadAsStringAsync();
        Assert.Contains("ContactVCardMaxImportMegabytes", body);
    }

    [Fact]
    public async Task Put_SizeFieldsOnly_SucceedsWithSecurityClaim_CountFieldRejectedWithoutUpdateClaim()
    {
        var factory = Factory.ForCaller(SizeOnly);
        using var client = factory.CreateClient();

        var sizesOnly = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            ContactVCardMaxImportMegabytes = 100,
            ContactVCardMaxExportMegabytes = 100,
            CalendarIcsMaxImportMegabytes = 10,
            CalendarIcsMaxExportMegabytes = 10,
            TaskIcsMaxImportMegabytes = 10,
            TaskIcsMaxExportMegabytes = 10,
            JournalIcsMaxImportMegabytes = 10,
            JournalIcsMaxExportMegabytes = 10,
        });
        sizesOnly.EnsureSuccessStatusCode();

        var withCountField = await client.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
        {
            JournalIcsMaxExportRows = new CapacityLimit { Value = 500 },
        });
        Assert.Equal(HttpStatusCode.Forbidden, withCountField.StatusCode);
    }

    // ── GET /api/import-limits (AC 21-22) ───────────────────────────────────────

    [Fact]
    public async Task ImportLimits_AuthenticatedWithNoClaims_ReturnsOk()
    {
        var factory = Factory.ForCaller([]);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(LimitsPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ImportLimits_Anonymous_ReturnsUnauthorized()
    {
        var factory = Factory.ForCaller(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(LimitsPath);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ImportLimits_BodyContainsTheDocumentedProperties()
    {
        var factory = Factory.ForCaller([]);
        using var client = factory.CreateClient();

        var body = await (await client.GetAsync(LimitsPath)).Content.ReadAsStringAsync();

        string[] expected =
        [
            "contactVCardMaxExportRows", "contactVCardMaxImportEntries", "contactVCardMaxImportMegabytes",
            "contactVCardMaxExportMegabytes",
            "calendarIcsMaxExportEvents", "calendarIcsMaxImportEvents", "calendarIcsMaxImportMegabytes",
            "calendarIcsMaxExportMegabytes",
            "taskIcsMaxExportTasks", "taskIcsMaxImportTasks", "taskIcsMaxImportMegabytes", "taskIcsMaxExportMegabytes",
            "journalIcsMaxExportRows", "journalIcsMaxImportEntries", "journalIcsMaxImportMegabytes",
            "journalIcsMaxExportMegabytes", "calendarIcsMaxAggregateExportWindowDays",
        ];
        foreach (var property in expected)
        {
            Assert.Contains($"\"{property}\"", body);
        }

        string[] mustNotAppear =
        [
            "updatedAt", "updatedBy", "updatedByDisplayName",
            "requireTwoFactor", "registrationRequireAdminApproval", "emailRequireConfirmation",
            "contractEndingWindowDays", "contractMaxSummaryContracts",
        ];
        foreach (var property in mustNotAppear)
        {
            Assert.DoesNotContain($"\"{property}\"", body);
        }
    }

    [Fact]
    public async Task ImportLimits_DefaultInstall_MatchesSystemSettingsDefaults()
    {
        var factory = Factory.ForCaller([]);
        using var client = factory.CreateClient();

        var dto = await (await client.GetAsync(LimitsPath)).Content.ReadFromJsonAsync<ImportLimitsDto>();

        Assert.NotNull(dto);
        Assert.Null(dto!.ContactVCardMaxExportRows);
        Assert.Null(dto.ContactVCardMaxImportEntries);
        Assert.Equal(64, dto.ContactVCardMaxImportMegabytes);
        Assert.Equal(64, dto.ContactVCardMaxExportMegabytes);
        // The calendar surface streams its export and import (issue #516, AC 6), so it ships like task and journal.
        Assert.Null(dto.CalendarIcsMaxExportEvents);
        Assert.Null(dto.CalendarIcsMaxImportEvents);
        Assert.Equal(10240, dto.CalendarIcsMaxImportMegabytes);
        Assert.Equal(10240, dto.CalendarIcsMaxExportMegabytes);
        // The task surface ships unlimited on counts and at 10 GB on size: its files carry attached files inline.
        Assert.Null(dto.TaskIcsMaxExportTasks);
        Assert.Null(dto.TaskIcsMaxImportTasks);
        Assert.Equal(10240, dto.TaskIcsMaxImportMegabytes);
        Assert.Equal(10240, dto.TaskIcsMaxExportMegabytes);
        // The journal surface follows it: entries carry their files and photos inline too.
        Assert.Null(dto.JournalIcsMaxExportRows);
        Assert.Null(dto.JournalIcsMaxImportEntries);
        Assert.Equal(10240, dto.JournalIcsMaxImportMegabytes);
        Assert.Equal(10240, dto.JournalIcsMaxExportMegabytes);
        Assert.Equal(SystemSettingsDefaults.CalendarIcsMaxAggregateExportWindowDays, dto.CalendarIcsMaxAggregateExportWindowDays);
    }

    [Fact] // Issue #518: the export dialog's window follows the administrator's setting, read claim-free
    public async Task ImportLimits_ServesTheSavedAggregateExportWindow()
    {
        using var admin = Factory.ClientFor(FullAccess);
        using var reader = Factory.ClientFor([]);
        try
        {
            (await admin.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate { CalendarIcsMaxAggregateExportWindowDays = 30 })).EnsureSuccessStatusCode();

            var dto = await (await reader.GetAsync(LimitsPath)).Content.ReadFromJsonAsync<ImportLimitsDto>();

            Assert.Equal(30, dto!.CalendarIcsMaxAggregateExportWindowDays);
        }
        finally
        {
            (await admin.PutAsJsonAsync(SettingsPath, new SystemSettingsUpdate
            {
                CalendarIcsMaxAggregateExportWindowDays = SystemSettingsDefaults.CalendarIcsMaxAggregateExportWindowDays,
            })).EnsureSuccessStatusCode();
        }
    }

    // No photo volume: these tests read the settings table as EF InMemory leaves it without EnsureCreated (no seeded
    // rows), and verifying a volume ensures the store is created.
    public class ApiFactory(IReadOnlyCollection<string>? permissions)
        : OdysseyApiFactory(permissions, ActorUserId,
            configuration: new Dictionary<string, string?> { [NoFileVolumeKey] = "true" });

    /// <summary>The class's shared host: every caller's claims travel per request (<see cref="SharedApiHostClients"/>).</summary>
    public sealed class Host() : ApiFactory([]);
}
