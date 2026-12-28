using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>
/// The contracts page's reading of its records' schedules: the last answer per contract, and after a save the wait for
/// the worker, which acts within about a minute (issue #777 §3.4).
/// </summary>
/// <param name="status">A contract's status as the page lists it, which a hold's wording names.</param>
/// <param name="changed">Renders the page.</param>
/// <param name="announce">Says a line for a contract through the page's live region.</param>
public sealed class ContractScheduleWatcher(
    IContractsApiClient contracts,
    TimeProvider time,
    Func<Guid, ContractStatus> status,
    Func<Task> changed,
    Func<Guid, string, Task> announce) : IDisposable
{
    /// <summary>How often a schedule is read again after a save, and for how long.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    private readonly Dictionary<Guid, ContractScheduleView> views = [];
    private CancellationTokenSource? waiting;
    private bool disposed;

    public ContractScheduleView? View(Guid contractId) => views.GetValueOrDefault(contractId);

    public void Forget(Guid contractId) => views.Remove(contractId);

    /// <summary>Reads the schedule. An earlier answer stays on screen meanwhile.</summary>
    public async Task LoadAsync(Guid contractId)
    {
        var view = Ensure(contractId);
        if (view.Schedule is null)
        {
            view.Failed = false;
            await changed();
            _ = announce(contractId, "Loading scheduled transactions…");
        }

        await ReadAsync(contractId, view);
    }

    /// <summary>Reads again on request. After a wait that took too long, it says whether the worker has acted since.</summary>
    public async Task RetryAsync(Guid contractId)
    {
        var view = Ensure(contractId);
        var waited = view.Progress == ContractScheduleView.Wait.Slow;
        await LoadAsync(contractId);
        if (waited && !view.Failed)
        {
            await SettleAsync(contractId, view, timedOut: true);
        }
    }

    /// <summary>Applies a dialog's save, and waits for the worker when it has something to create.</summary>
    /// <param name="wait">The record is open, so there is a section to report in.</param>
    public async Task ApplyAsync(Guid contractId, ExistingContractTransactionSchedule saved, bool wait)
    {
        StopWaiting();
        var view = Ensure(contractId);
        view.Ticket++;
        view.Schedule = saved;
        view.Failed = false;
        view.SavedAtRun = saved.LastRunAtUtc;

        if (wait && ContractScheduleText.WillCreate(saved))
        {
            view.Progress = ContractScheduleView.Wait.Creating;
            waiting = new CancellationTokenSource();
            _ = PollAsync(contractId, view, waiting.Token);
            await changed();
            await announce(contractId, "Creating transactions. This can take a minute.");
            return;
        }

        await changed();
        if (HoldLine(contractId, saved) is { } hold)
        {
            await announce(contractId, hold);
        }
    }

    /// <summary>Ends the wait: its record was closed, another was opened, or the page is going away.</summary>
    public void StopWaiting()
    {
        waiting?.Cancel();
        waiting?.Dispose();
        waiting = null;
        foreach (var view in views.Values)
        {
            view.Progress = ContractScheduleView.Wait.None;
        }
    }

    public void Dispose()
    {
        disposed = true;
        StopWaiting();
    }

    private ContractScheduleView Ensure(Guid contractId)
    {
        if (!views.TryGetValue(contractId, out var view))
        {
            views[contractId] = view = new ContractScheduleView();
        }

        return view;
    }

    /// <summary>One read, dropped when a newer one or a save has overtaken it.</summary>
    private async Task ReadAsync(Guid contractId, ContractScheduleView view)
    {
        var ticket = ++view.Ticket;
        var result = await contracts.GetTransactionScheduleAsync(contractId);
        if (ticket != view.Ticket || disposed)
        {
            return;
        }

        view.Failed = !result.IsSuccess;
        if (result is { IsSuccess: true, Value: { } schedule })
        {
            view.Schedule = schedule;
        }

        await changed();
        if (view.Failed)
        {
            await announce(contractId, "Couldn't load scheduled transactions.");
        }
    }

    private async Task PollAsync(Guid contractId, ContractScheduleView view, CancellationToken ct)
    {
        try
        {
            for (var waited = Interval; waited <= Limit; waited += Interval)
            {
                await Task.Delay(Interval, time, ct);
                await ReadAsync(contractId, view);
                ct.ThrowIfCancellationRequested();
                if (view.Failed)
                {
                    view.Progress = ContractScheduleView.Wait.None;
                    await changed();
                    return;
                }

                await SettleAsync(contractId, view, timedOut: waited == Limit);
                if (view.Progress != ContractScheduleView.Wait.Creating)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // StopWaiting has already reset what the section shows.
        }
    }

    // Two server values are compared, so nothing here depends on the browser's clock being right.
    private async Task SettleAsync(Guid contractId, ContractScheduleView view, bool timedOut)
    {
        var schedule = view.Schedule!;
        string? line = null;
        if (!ContractScheduleText.WillCreate(schedule))
        {
            view.Progress = ContractScheduleView.Wait.None;
            line = HoldLine(contractId, schedule);
        }
        else if (schedule.LastRunAtUtc != view.SavedAtRun)
        {
            view.Progress = ContractScheduleView.Wait.None;
            line = "Scheduled transactions are up to date.";
        }
        else if (timedOut)
        {
            view.Progress = ContractScheduleView.Wait.Slow;
            line = "Still creating transactions. This is taking longer than usual. Try again later.";
        }

        await changed();
        if (line is not null)
        {
            await announce(contractId, line);
        }
    }

    private string? HoldLine(Guid contractId, ExistingContractTransactionSchedule schedule) =>
        schedule.Enabled && ContractScheduleText.HoldFor(schedule, status(contractId)) is { } hold ? $"On hold: {hold.Title}." : null;
}
