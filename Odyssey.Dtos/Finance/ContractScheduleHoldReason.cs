namespace Odyssey.Dtos.Finance;

/// <summary>Why an opted-in contract creates no payments right now (issue #776). Computed on read, never stored.</summary>
public enum ContractScheduleHoldReason
{
    None = 0,

    /// <summary>The contract is not Active or Upcoming.</summary>
    ContractNotInForce = 1,

    /// <summary>No account is chosen, or the chosen one was deleted.</summary>
    AccountMissing = 2,

    /// <summary>The account is closed or archived, or its currency is archived.</summary>
    AccountUnavailable = 3,

    /// <summary>An amount to create cannot be converted to the account's currency.</summary>
    NoExchangeRate = 4,

    /// <summary>A converted amount does not fit <see cref="MoneyBounds"/>.</summary>
    AmountOutOfRange = 5,
}
