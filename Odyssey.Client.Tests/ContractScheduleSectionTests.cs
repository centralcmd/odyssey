using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>The Scheduled transactions section of a contract record: every state of issue #777 §3.1.</summary>
public sealed class ContractScheduleSectionTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    private readonly BunitContext ctx = new();
    private readonly ExistingContract contract = new()
    {
        ContractId = Guid.NewGuid(),
        Name = "Apartment Lease",
        Status = ContractStatus.Paused,
        CreatedAtUtc = Now.UtcDateTime,
    };

    public ContractScheduleSectionTests()
    {
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        ctx.Services.AddSingleton<RelativeTimeTicker>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ctx.DisposeAsync();

    private static ContractScheduleSeries Series(string? label = "Rent", DateOnly? due = null, bool blocks = false) =>
        new() { TermId = Guid.NewGuid(), Label = label, NextDueDate = due, BlocksSchedule = blocks };

    private static ExistingContractTransactionSchedule Schedule(params ContractScheduleSeries[] series) => new()
    {
        ContractId = Guid.NewGuid(),
        Enabled = true,
        Account = new ContractAccountReference { AccountId = Guid.NewGuid(), Name = "Everyday Checking", Type = AccountType.CheckingAccount },
        AheadDays = 90,
        GeneratedThrough = new DateOnly(2027, 3, 28),
        LastRunAtUtc = Now.UtcDateTime.AddHours(-3),
        Series = [.. series],
    };

    private IRenderedComponent<ContractScheduleSection> Render(
        ExistingContractTransactionSchedule? schedule,
        bool canWrite = true,
        bool failed = false,
        bool canReadRates = true,
        ContractScheduleView.Wait progress = ContractScheduleView.Wait.None,
        ExistingAccount? account = null) =>
        ctx.Render<ContractScheduleSection>(p => p
            .Add(s => s.Contract, contract)
            .Add(s => s.View, new ContractScheduleView { Schedule = schedule, Failed = failed, Progress = progress })
            .Add(s => s.Account, account)
            .Add(s => s.CanWrite, canWrite)
            .Add(s => s.CanReadExchangeRates, canReadRates));

    private static string? Meta(IRenderedComponent<ContractScheduleSection> cut) =>
        cut.FindComponent<OdsSectionDivider>().Instance.Meta;

    private static IReadOnlyList<string?> Problems(IRenderedComponent<ContractScheduleSection> cut) =>
        [.. cut.FindComponents<OdsProblemAlert>().Select(a => a.Instance.Title)];

    private static string Text(IRenderedComponent<ContractScheduleSection> cut) =>
        string.Join(' ', cut.Find(".con-section").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void Before_the_first_read_it_is_busy_and_says_nothing_about_the_state()
    {
        var cut = Render(null);

        Assert.NotNull(cut.Find("[aria-busy='true']"));
        Assert.Null(Meta(cut));
    }

    [Fact]
    public void A_failed_first_read_offers_a_retry_and_nothing_else()
    {
        var cut = Render(null, failed: true);

        Assert.Equal(["Couldn't load scheduled transactions"], Problems(cut));
        Assert.Contains("Try again", Text(cut), StringComparison.Ordinal);
        Assert.Null(Meta(cut));
        Assert.Empty(cut.FindAll("table"));
    }

    [Fact]
    public void A_failed_later_read_leaves_the_tiles_and_the_table_in_place()
    {
        var cut = Render(Schedule(Series()), failed: true);

        Assert.Equal(["Couldn't load scheduled transactions"], Problems(cut));
        Assert.Equal(4, cut.FindComponents<OdsInfoTile>().Count);
        Assert.Single(cut.FindAll("table"));
    }

    [Theory]
    [InlineData(true, false, "Off. Choose Scheduled transactions in this contract's menu to create its payments ahead of time.")]
    [InlineData(false, false, "Off for this contract.")]
    [InlineData(true, true, "ahead of time. Payments already created stay in the account.")]
    public void Off_points_a_writer_to_the_menu_and_says_what_stays(bool canWrite, bool ran, string expected)
    {
        var schedule = Schedule();
        schedule.Enabled = false;
        schedule.GeneratedThrough = ran ? schedule.GeneratedThrough : null;

        var cut = Render(schedule, canWrite);

        Assert.Equal("Off", Meta(cut));
        Assert.EndsWith(expected, Text(cut), StringComparison.Ordinal);
        Assert.Empty(cut.FindComponents<OdsInfoTile>());
    }

    [Fact]
    public void On_shows_the_choices_what_was_created_and_one_row_per_term()
    {
        var cut = Render(
            Schedule(Series("Rent", new DateOnly(2027, 1, 1)), Series(null)),
            account: new ExistingAccount
            {
                AccountId = Guid.NewGuid(),
                Name = "Everyday Checking",
                Description = "",
                AccountNumber = "1234 56",
                CurrencyCode = "USD",
                Opened = Now.UtcDateTime,
            });

        Assert.Equal("On", Meta(cut));
        Assert.Empty(Problems(cut));
        var text = Text(cut);
        foreach (var expected in new[] { "Everyday Checking", "1234 56 · USD", "90 days", OdsDates.Long(new DateOnly(2027, 3, 28)), "3 h ago" })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        var rows = cut.FindAll("tbody tr");
        Assert.Equal(2, rows.Count);
        Assert.Contains(OdsDates.Long(new DateOnly(2027, 1, 1)), rows[0].TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Created when it is within", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Unnamed term", rows[1].TextContent, StringComparison.Ordinal);
        Assert.Contains("None", rows[1].TextContent, StringComparison.Ordinal);
        Assert.Contains("Use Create payments again for earlier ones.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_schedule_the_worker_has_not_reached_says_not_yet()
    {
        var schedule = Schedule(Series());
        schedule.GeneratedThrough = null;
        schedule.LastRunAtUtc = null;

        var cut = Render(schedule);

        Assert.Equal(2, cut.FindComponents<OdsInfoTile>().Count(t => t.Markup.Contains("Not yet", StringComparison.Ordinal)));
        Assert.Empty(cut.FindAll(".con-sch-note"));
    }

    /// <summary>Compared with today plus the window, not with <c>generatedThrough</c>, which lags until the worker has run.</summary>
    [Theory]
    [InlineData(90, false)]
    [InlineData(91, true)]
    public void A_payment_beyond_the_window_says_when_it_is_created(int daysAhead, bool noted)
    {
        var due = DateOnly.FromDateTime(Now.UtcDateTime).AddDays(daysAhead);

        var cut = Render(Schedule(Series("Premium", due)));

        Assert.Equal(noted, cut.Markup.Contains("Created when it is within 90 days", StringComparison.Ordinal));
    }

    [Fact]
    public void One_day_is_singular()
    {
        var schedule = Schedule(Series("Premium", new DateOnly(2027, 6, 1)));
        schedule.AheadDays = 1;

        Assert.Contains("Created when it is within 1 day<", Render(schedule).Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ContractScheduleHoldReason.ContractNotInForce, "Waiting for the contract", "This one is paused.", null)]
    [InlineData(ContractScheduleHoldReason.AccountMissing, "Choose an account", "The account no longer exists.", "Choose account")]
    [InlineData(ContractScheduleHoldReason.AccountUnavailable, "Account can't be used", "Everyday Checking is closed or archived", "Choose account")]
    [InlineData(ContractScheduleHoldReason.NoExchangeRate, "Exchange rate missing", "An amount in Rent has no exchange rate", "Set exchange rate")]
    [InlineData(ContractScheduleHoldReason.AmountOutOfRange, "Amount too large", "Rent is too large to convert", null)]
    public void A_hold_says_why_marks_the_term_and_offers_the_fix_there_is(
        ContractScheduleHoldReason reason, string title, string detail, string? action)
    {
        var schedule = Schedule(Series("Rent", new DateOnly(2027, 9, 1), blocks: true));
        schedule.HoldReason = reason;

        var cut = Render(schedule);

        Assert.Equal("On hold", Meta(cut));
        var alert = Assert.Single(cut.FindComponents<OdsProblemAlert>()).Instance;
        Assert.Equal(title, alert.Title);
        Assert.Contains(detail, alert.Detail, StringComparison.Ordinal);
        Assert.Equal(action, alert.ActionLabel);
        // The page's announcer says it once; the alert itself stays quiet.
        Assert.Equal(OdsAlertLive.None, alert.Live);
        Assert.Contains("Stops this contract", cut.Find("tbody tr").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Created when it is within", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Use Create payments again", cut.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ContractScheduleHoldReason.AccountMissing)]
    [InlineData(ContractScheduleHoldReason.NoExchangeRate)]
    public void A_reader_gets_the_reason_without_a_button_they_cannot_use(ContractScheduleHoldReason reason)
    {
        var schedule = Schedule(Series());
        schedule.HoldReason = reason;

        var cut = Render(schedule, canWrite: false, canReadRates: false);

        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void With_no_term_to_schedule_it_says_what_is_missing()
    {
        var cut = Render(Schedule());

        Assert.Contains("No recurring amount to schedule. Add a term with an amount and an interval.", Text(cut), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("table"));
        Assert.Equal(4, cut.FindComponents<OdsInfoTile>().Count);
    }

    [Fact]
    public void Waiting_for_the_worker_adds_its_line_and_a_long_wait_offers_refresh()
    {
        var creating = Render(Schedule(Series()), progress: ContractScheduleView.Wait.Creating);
        Assert.Contains("Creating transactions. This can take a minute.", Text(creating), StringComparison.Ordinal);
        Assert.Single(creating.FindAll("table"));

        var slow = Render(Schedule(Series()), progress: ContractScheduleView.Wait.Slow);
        Assert.Equal(["Still creating transactions"], Problems(slow));
        Assert.Equal("Refresh", slow.Find("button").TextContent.Replace("refresh", "", StringComparison.Ordinal).Trim());
    }

    /// <summary>The frame scrolls on its own at phone width, so the keyboard has to reach it and hear what it is.</summary>
    [Fact]
    public void The_scrolling_frame_is_a_named_focusable_region_and_the_heading_can_take_focus()
    {
        var cut = Render(Schedule(Series()));

        var frame = cut.Find("[role='region']");
        Assert.Equal("0", frame.GetAttribute("tabindex"));
        Assert.Equal("Scheduled transactions by term, Apartment Lease", frame.GetAttribute("aria-label"));
        Assert.All(cut.FindAll("thead th"), th => Assert.Equal("col", th.GetAttribute("scope")));
        Assert.Equal("-1", cut.Find($"#{ContractScheduleSection.HeadingIdFor(contract.ContractId)}").GetAttribute("tabindex"));
    }
}
