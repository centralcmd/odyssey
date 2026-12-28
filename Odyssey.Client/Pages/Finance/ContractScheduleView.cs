using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>One contract's schedule as the page last read it, and what it is waiting for.</summary>
public sealed class ContractScheduleView
{
    /// <summary>What the worker is doing about the last save.</summary>
    public enum Wait
    {
        None,
        Creating,
        Slow,
    }

    /// <summary>The last read. Kept while a later one is under way, so the section never blanks.</summary>
    public ExistingContractTransactionSchedule? Schedule { get; set; }

    /// <summary>The latest read failed.</summary>
    public bool Failed { get; set; }

    public Wait Progress { get; set; }

    /// <summary>The <c>lastRunAtUtc</c> of the save being waited on: the worker has acted once it differs.</summary>
    public DateTime? SavedAtRun { get; set; }

    /// <summary>The newest request's number. An answer to an older one is dropped.</summary>
    public int Ticket { get; set; }
}
