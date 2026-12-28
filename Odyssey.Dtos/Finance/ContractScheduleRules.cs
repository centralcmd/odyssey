namespace Odyssey.Dtos.Finance;

/// <summary>How far ahead a contract may create its payments, in days (issue #776). Named by the API and the client.</summary>
public static class ContractScheduleRules
{
    public const int MinAheadDays = 1;

    /// <summary>A year, leap day included.</summary>
    public const int MaxAheadDays = 366;

    /// <summary>What a contract that has never opted in starts with.</summary>
    public const int DefaultAheadDays = 90;
}
